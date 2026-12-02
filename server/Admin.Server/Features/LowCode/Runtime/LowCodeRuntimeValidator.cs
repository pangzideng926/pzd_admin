using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Users.Entities;
using FluentValidation;
using FluentValidation.Results;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 经过类型转换、默认值填充与权限裁剪后的单身明细行模型。
/// </summary>
internal sealed class NormalizedDetailRow
{
    public long? Id { get; init; }
    public int Sort { get; init; }
    public bool IsNew => !Id.HasValue;
    public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);
    public HashSet<string> PendingSerialFields { get; } = new(StringComparer.Ordinal);
    public HashSet<string> ConversionErrorFields { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 经过完整校验后的保存负载（单头 + 各明细表）。
/// </summary>
internal sealed class ValidatedSavePayload
{
    public Dictionary<string, object?> HeaderValues { get; } = new(StringComparer.Ordinal);
    public HashSet<string> PendingHeaderSerialFields { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<NormalizedDetailRow>> DetailRows { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<long>> DeletedDetailIds { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 低代码运行时写入校验器：
/// 按 13 步命令管线拆分提供空白行剔除与 record 保护、类型转换（Step 4）、字段权限裁剪与回填核验（Step 5）、
/// Compute 计算（Step 6）以及字段约束与数据源/唯一性校验（Step 4 约束阶段）能力，错误路径严格遵循 §7.10 契约。
/// </summary>
internal sealed class LowCodeRuntimeValidator(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ILowCodeRuleEngine ruleEngine,
    ISystemPageSourceRegistry? systemSourceRegistry = null,
    IRuleReferenceLoader? referenceLoader = null,
    ILowCodeOptionsService? optionsService = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 兼容旧调用方的组合校验入口（供 Excel 导入等批量编排复用）：依次完成 Step 4/5 归一化、Step 5 回填核验、Step 6 Compute、约束与 save 阶段规则校验。
    /// </summary>
    public async Task<ValidatedSavePayload> ValidateAndNormalizeAsync(
        PageConfig config,
        JsonElement body,
        bool isUpdate,
        long tenantId,
        long? existingHeaderId,
        IReadOnlyDictionary<string, object?>? existingHeaderValues,
        IReadOnlyDictionary<string, Dictionary<long, Dictionary<string, object?>>>? existingDetailsByTable,
        IReadOnlyDictionary<string, string> fieldPermissions,
        CancellationToken ct)
    {
        var failures = new List<ValidationFailure>();
        var payload = NormalizeAndCrop(
            config,
            body,
            isUpdate,
            existingHeaderValues,
            existingDetailsByTable,
            fieldPermissions,
            failures,
            out var headerConversionErrorFields);

        await VerifySourceFillAsync(config, payload, ct);

        var ruleContext = await BuildRuleEvalContextAsync(
            config,
            payload.HeaderValues,
            BuildDetailDicts(payload),
            paramSnapshot: null,
            tenantId,
            existingHeaderId,
            docStatus: 0,
            userContext: null,
            ct);

        ApplyComputeRules(config, payload, ruleContext);

        await ValidateConstraintsAsync(
            config,
            payload,
            isUpdate,
            tenantId,
            existingHeaderId,
            headerConversionErrorFields,
            failures,
            ct);

        var detailRowDicts = BuildDetailDicts(payload);
        var evalCtx = await BuildRuleEvalContextAsync(
            config,
            payload.HeaderValues,
            detailRowDicts,
            paramSnapshot: null,
            tenantId,
            existingHeaderId,
            docStatus: 0,
            userContext: null,
            ct);

        var issues = ruleEngine.EvaluateValidateIssues(config, evalCtx, stage: "save", trigger: "save");
        foreach (var issue in issues)
        {
            if (string.Equals(issue.Level, "warn", StringComparison.Ordinal))
                continue;

            var targetField = !string.IsNullOrWhiteSpace(issue.Field) ? issue.Field : issue.Target;
            if (string.IsNullOrWhiteSpace(targetField))
            {
                throw new BizException(issue.Message, 422, 422);
            }

            var errPath = issue.ScopeKind == "detail" && issue.DetailCode is not null && issue.RowIndex.HasValue
                ? $"details.{issue.DetailCode}[{issue.RowIndex.Value}].{targetField}"
                : $"head.{targetField}";

            failures.Add(new ValidationFailure(errPath, issue.Message)
            {
                ErrorCode = "RULE_VALIDATION_FAILED"
            });
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        return payload;
    }

    /// <summary>
    /// Step 4a + Step 5a：剔除空白明细行、拒绝手工修改 record 执行记录表、类型转换，并按字段权限与流水号规则裁剪提交值。
    /// </summary>
    public ValidatedSavePayload NormalizeAndCrop(
        PageConfig config,
        JsonElement body,
        bool isUpdate,
        IReadOnlyDictionary<string, object?>? existingHeaderValues,
        IReadOnlyDictionary<string, Dictionary<long, Dictionary<string, object?>>>? existingDetailsByTable,
        IReadOnlyDictionary<string, string> fieldPermissions,
        List<ValidationFailure> failures,
        out HashSet<string> headerConversionErrorFields,
        IReadOnlySet<string>? writebackProtectedPaths = null,
        bool allowIncompleteDraft = false)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new BizException("请求体必须是 JSON 对象");
        }

        var payload = new ValidatedSavePayload();
        headerConversionErrorFields = new HashSet<string>(StringComparer.Ordinal);

        // 1. 单头类型转换、默认值注入与权限/流水号/回写槽位裁剪
        var headerFields = config.Header?.Fields ?? [];
        foreach (var field in headerFields)
        {
            var permPath = $"header.{field.Code}";
            var isWritebackProtected = writebackProtectedPaths is not null && writebackProtectedPaths.Contains(permPath);
            var isReadOnlyOrHidden = IsReadOnlyOrHidden(fieldPermissions, permPath) || isWritebackProtected;
            var isSerial = IsSerialField(field);

            object? convertedValue = null;
            var hasConversionError = false;

            if (isUpdate && isReadOnlyOrHidden)
            {
                if (existingHeaderValues is not null && existingHeaderValues.TryGetValue(field.Code, out var prev))
                {
                    convertedValue = prev;
                }
            }
            else if (isSerial)
            {
                // Step 5：流水号字段忽略客户端提交值且编辑不可改
                if (isUpdate)
                {
                    if (existingHeaderValues is not null && existingHeaderValues.TryGetValue(field.Code, out var prev) && !IsNullOrEmptyValue(prev))
                    {
                        convertedValue = prev;
                    }
                    else
                    {
                        payload.PendingHeaderSerialFields.Add(field.Code);
                    }
                }
                else
                {
                    payload.PendingHeaderSerialFields.Add(field.Code);
                }
            }
            else
            {
                if (!isReadOnlyOrHidden && TryGetPropertyIgnoreCase(body, field.Code, out var rawEl))
                {
                    if (!TryConvertFieldValue(field, rawEl, out convertedValue, out var errMsg))
                    {
                        if (!allowIncompleteDraft)
                        {
                            failures.Add(new ValidationFailure($"head.{field.Code}", errMsg!));
                        }
                        hasConversionError = true;
                        convertedValue = null;
                    }
                }

                if (!hasConversionError && !isUpdate && IsNullOrEmptyValue(convertedValue))
                {
                    convertedValue = ResolveNonSerialDefault(field);
                }

                if (!isUpdate && isWritebackProtected && convertedValue is null && field.DataType is "decimal" or "int")
                {
                    convertedValue = field.DataType == "int" ? 0 : 0m;
                }

                if (allowIncompleteDraft && convertedValue is null && field.Required)
                {
                    convertedValue = ResolveIncompleteDraftNotNullFallback(field);
                }
            }

            if (hasConversionError)
            {
                headerConversionErrorFields.Add(field.Code);
            }

            payload.HeaderValues[field.Code] = convertedValue;
        }

        // 2. 单身明细行（blankRow 剔除、kind == "record" 拒绝、类型转换与权限裁剪）
        var details = config.Details ?? [];
        foreach (var detail in details)
        {
            var detailRows = new List<NormalizedDetailRow>();
            payload.DetailRows[detail.Code] = detailRows;

            var existingDetailMap = existingDetailsByTable is not null
                && existingDetailsByTable.TryGetValue(detail.Code, out var map)
                    ? map
                    : new Dictionary<long, Dictionary<string, object?>>();

            var isRecordDetail = string.Equals(detail.Kind, "record", StringComparison.Ordinal);
            var hasSubmittedDetailProp = TryGetPropertyIgnoreCase(body, detail.Code, out var detailProp)
                && detailProp.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

            var submittedElements = new List<JsonElement>();
            if (hasSubmittedDetailProp)
            {
                if (detailProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in detailProp.EnumerateArray())
                    {
                        // Step 4：提交前先剔除“所有业务字段均为空且无已有 ID”的空白行
                        if (IsBlankDetailRow(item, detail))
                            continue;

                        submittedElements.Add(item);
                    }
                }
                else
                {
                    if (isRecordDetail)
                    {
                        throw new BizException("执行记录表不允许手工编辑或删除，请通过业务操作追加", 422, 422);
                    }

                    failures.Add(new ValidationFailure($"details.{detail.Code}", $"{detail.Title}必须是数组"));
                    payload.DeletedDetailIds[detail.Code] = [];
                    continue;
                }
            }

            // Step 4：kind == "record" 执行记录表禁止手工新增、修改或删除
            if (isRecordDetail)
            {
                if (!isUpdate)
                {
                    if (submittedElements.Count > 0)
                    {
                        throw new BizException("执行记录表不允许手工编辑或删除，请通过业务操作追加", 422, 422);
                    }

                    payload.DeletedDetailIds[detail.Code] = [];
                    continue;
                }

                if (!hasSubmittedDetailProp)
                {
                    CopyExistingRecordRows(detail, existingDetailMap, detailRows);
                    payload.DeletedDetailIds[detail.Code] = [];
                    continue;
                }

                ValidateUnmodifiedRecordRowsOrThrow(detail, submittedElements, existingDetailMap);
                CopyExistingRecordRows(detail, existingDetailMap, detailRows);
                payload.DeletedDetailIds[detail.Code] = [];
                continue;
            }

            if (!isUpdate && !detail.AllowAdd && submittedElements.Count > 0)
            {
                failures.Add(new ValidationFailure($"details.{detail.Code}", $"{detail.Title}不允许新增明细行"));
                payload.DeletedDetailIds[detail.Code] = [];
                continue;
            }

            var seenExistingIds = new HashSet<long>();

            for (var rowIdx = 0; rowIdx < submittedElements.Count; rowIdx++)
            {
                var rowEl = submittedElements[rowIdx];
                var rowPrefix = $"details.{detail.Code}[{rowIdx}]";

                if (rowEl.ValueKind != JsonValueKind.Object)
                {
                    failures.Add(new ValidationFailure(rowPrefix, $"{detail.Title}第 {rowIdx + 1} 行格式无效"));
                    continue;
                }

                long? rowId = null;
                if (TryGetPropertyIgnoreCase(rowEl, "id", out var idEl)
                    && idEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    if (!TryParseSnowflakeId(idEl, out var parsedId))
                    {
                        failures.Add(new ValidationFailure($"{rowPrefix}.id", $"{detail.Title}第 {rowIdx + 1} 行标识格式无效"));
                        continue;
                    }

                    if (parsedId > 0)
                    {
                        rowId = parsedId;
                    }
                }

                Dictionary<string, object?>? existingRowValues = null;
                if (rowId.HasValue)
                {
                    if (!isUpdate || !existingDetailMap.TryGetValue(rowId.Value, out existingRowValues))
                    {
                        failures.Add(new ValidationFailure($"{rowPrefix}.id", $"{detail.Title}第 {rowIdx + 1} 行记录不存在或不属于当前单据"));
                        continue;
                    }

                    if (!seenExistingIds.Add(rowId.Value))
                    {
                        failures.Add(new ValidationFailure($"{rowPrefix}.id", $"{detail.Title}第 {rowIdx + 1} 行重复提交"));
                        continue;
                    }
                }
                else if (!detail.AllowAdd)
                {
                    failures.Add(new ValidationFailure(rowPrefix, $"{detail.Title}不允许新增明细行"));
                    continue;
                }

                var rowSort = rowIdx + 1;
                if (TryGetPropertyIgnoreCase(rowEl, "sort", out var sortEl)
                    && sortEl.ValueKind == JsonValueKind.Number
                    && sortEl.TryGetInt32(out var parsedSort)
                    && parsedSort > 0)
                {
                    rowSort = parsedSort;
                }

                var normalizedRow = new NormalizedDetailRow
                {
                    Id = rowId,
                    Sort = rowSort
                };

                var isNewRow = !rowId.HasValue;
                foreach (var field in detail.Fields ?? [])
                {
                    var permPath = $"details.{detail.Code}.{field.Code}";
                    var isWritebackProtected = writebackProtectedPaths is not null && writebackProtectedPaths.Contains(permPath);
                    var isReadOnlyOrHidden = IsReadOnlyOrHidden(fieldPermissions, permPath) || isWritebackProtected;
                    var isSerial = IsSerialField(field);
                    var fieldPath = $"{rowPrefix}.{field.Code}";

                    object? convertedValue = null;
                    var hasConversionError = false;

                    if (!isNewRow && isReadOnlyOrHidden)
                    {
                        if (existingRowValues is not null && existingRowValues.TryGetValue(field.Code, out var prev))
                        {
                            convertedValue = prev;
                        }
                    }
                    else if (isSerial)
                    {
                        if (!isNewRow)
                        {
                            if (existingRowValues is not null && existingRowValues.TryGetValue(field.Code, out var prev) && !IsNullOrEmptyValue(prev))
                            {
                                convertedValue = prev;
                            }
                            else
                            {
                                normalizedRow.PendingSerialFields.Add(field.Code);
                            }
                        }
                        else
                        {
                            normalizedRow.PendingSerialFields.Add(field.Code);
                        }
                    }
                    else
                    {
                        if (!isReadOnlyOrHidden && TryGetPropertyIgnoreCase(rowEl, field.Code, out var rawEl))
                        {
                            if (!TryConvertFieldValue(field, rawEl, out convertedValue, out var errMsg))
                            {
                                if (!allowIncompleteDraft)
                                {
                                    failures.Add(new ValidationFailure(fieldPath, errMsg!));
                                }
                                hasConversionError = true;
                                convertedValue = null;
                            }
                        }

                        if (!hasConversionError && isNewRow && IsNullOrEmptyValue(convertedValue))
                        {
                            convertedValue = ResolveNonSerialDefault(field);
                        }

                        if (isNewRow && isWritebackProtected && convertedValue is null && field.DataType is "decimal" or "int")
                        {
                            convertedValue = field.DataType == "int" ? 0 : 0m;
                        }

                        if (allowIncompleteDraft && convertedValue is null && field.Required)
                        {
                            convertedValue = ResolveIncompleteDraftNotNullFallback(field);
                        }
                    }

                    if (hasConversionError)
                    {
                        normalizedRow.ConversionErrorFields.Add(field.Code);
                    }

                    normalizedRow.Values[field.Code] = convertedValue;
                }

                detailRows.Add(normalizedRow);
            }

            var deletedIds = existingDetailMap.Keys
                .Where(existingId => !seenExistingIds.Contains(existingId))
                .ToList();

            if (isUpdate && deletedIds.Count > 0 && !detail.AllowDelete)
            {
                failures.Add(new ValidationFailure($"details.{detail.Code}", $"{detail.Title}不允许删除明细行"));
            }

            payload.DeletedDetailIds[detail.Code] = deletedIds;
        }

        return payload;
    }

    /// <summary>
    /// Step 5b：按字段 <c>Source.Fill</c> 声明从数据源重新核验并覆盖回填字段值，防止客户端篡改。
    /// </summary>
    public async Task VerifySourceFillAsync(
        PageConfig config,
        ValidatedSavePayload payload,
        CancellationToken ct)
    {
        if (optionsService is null)
            return;

        var headerFields = config.Header?.Fields ?? [];
        var headerFieldsByCode = headerFields.ToDictionary(f => f.Code, StringComparer.Ordinal);
        await VerifyTableRowSourceFillAsync(headerFields, headerFieldsByCode, payload.HeaderValues, ct);

        foreach (var detail in config.Details ?? [])
        {
            if (string.Equals(detail.Kind, "record", StringComparison.Ordinal))
                continue;

            var rows = payload.DetailRows.GetValueOrDefault(detail.Code);
            if (rows is null || rows.Count == 0)
                continue;

            var detailFields = detail.Fields ?? [];
            var detailFieldsByCode = detailFields.ToDictionary(f => f.Code, StringComparer.Ordinal);
            foreach (var row in rows)
            {
                await VerifyTableRowSourceFillAsync(detailFields, detailFieldsByCode, row.Values, ct);
            }
        }
    }

    private async Task VerifyTableRowSourceFillAsync(
        IReadOnlyList<FieldConfig> fields,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        IDictionary<string, object?> rowValues,
        CancellationToken ct)
    {
        foreach (var field in fields)
        {
            if (field.Source?.Fill is not { ValueKind: JsonValueKind.Object } fillEl)
                continue;

            if (!rowValues.TryGetValue(field.Code, out var rawVal) || IsNullOrEmptyValue(rawVal))
                continue;

            var valueStr = Convert.ToString(rawVal, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(valueStr))
                continue;

            RuntimeOptionsResponse optionsResp;
            try
            {
                optionsResp = await optionsService!.QueryOptionsAsync(new RuntimeOptionsQueryRequest
                {
                    Source = field.Source,
                    Values = [JsonSerializer.SerializeToElement(valueStr, JsonOptions)],
                    Page = 1,
                    PageSize = 20
                }, ct);
            }
            catch (BizException)
            {
                continue;
            }

            var matched = optionsResp.Items.FirstOrDefault(item =>
                string.Equals(Convert.ToString(item.Value, CultureInfo.InvariantCulture), valueStr, StringComparison.Ordinal));
            if (matched?.Raw is null)
                continue;

            foreach (var prop in fillEl.EnumerateObject())
            {
                var targetCode = prop.Name;
                var sourceCol = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                if (string.IsNullOrWhiteSpace(targetCode) || string.IsNullOrWhiteSpace(sourceCol))
                    continue;

                if (!fieldsByCode.TryGetValue(targetCode, out var targetField))
                    continue;

                if (!matched.Raw.TryGetValue(sourceCol, out var rawFillVal))
                    continue;

                if (rawFillVal is null)
                {
                    rowValues[targetCode] = null;
                    continue;
                }

                var fillObjEl = JsonSerializer.SerializeToElement(rawFillVal, JsonOptions);
                if (TryConvertFieldValue(targetField, fillObjEl, out var convertedFill, out _))
                {
                    rowValues[targetCode] = convertedFill;
                }
            }
        }
    }

    /// <summary>
    /// 构建包含 <c>head.*</c>、<c>details.*</c>、<c>ref.*</c>、<c>param.*</c>、<c>user.*</c> 与 <c>today</c> 的完整规则求值上下文。
    /// </summary>
    public async Task<RuleEvalContext> BuildRuleEvalContextAsync(
        PageConfig config,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> detailRowDicts,
        IParamSnapshot? paramSnapshot,
        long tenantId,
        long? recordId,
        int docStatus,
        IReadOnlyDictionary<string, object?>? userContext,
        CancellationToken ct)
    {
        var headerCtx = new Dictionary<string, object?>(headerValues, StringComparer.Ordinal)
        {
            ["doc_status"] = docStatus
        };
        if (recordId.HasValue && recordId.Value > 0)
        {
            headerCtx["id"] = recordId.Value;
        }

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? refData = null;
        IReadOnlyDictionary<string, object?>? paramValues = null;

        if (referenceLoader is not null)
        {
            if (referenceLoader.ExtractReferencedFields(config).Count > 0)
            {
                refData = await referenceLoader.LoadRefDataAsync(
                    db,
                    config,
                    tenantId,
                    headerCtx,
                    detailRowDicts,
                    rowIndex: null,
                    detailCode: null,
                    ct);
            }

            if (paramSnapshot is not null && referenceLoader.ExtractReferencedParamKeys(config).Count > 0)
            {
                paramValues = await referenceLoader.ResolveParamValuesAsync(paramSnapshot, config, scopeContext: null, ct);
            }
        }

        return new RuleEvalContext
        {
            Header = headerCtx,
            Details = detailRowDicts,
            RefData = refData,
            ParamValues = paramValues,
            User = userContext ?? BuildDefaultUserContext(tenantId),
            Today = DateOnly.FromDateTime(DateTime.UtcNow)
        };
    }

    /// <summary>
    /// Step 6：执行 <c>compute</c> 计算规则并清理被计算规则接管的待生成流水号标记。
    /// </summary>
    public void ApplyComputeRules(PageConfig config, ValidatedSavePayload payload, RuleEvalContext context)
    {
        var detailRowDicts = BuildDetailDicts(payload);
        ruleEngine.ApplyComputeRules(config, context, payload.HeaderValues, detailRowDicts);

        foreach (var rule in (config.Rules ?? []).Where(r => string.Equals(r.Type, "compute", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(r.Target)))
        {
            if (rule.Scope is null || rule.Scope.IsHeader)
            {
                payload.PendingHeaderSerialFields.Remove(rule.Target!);
            }
            else if (rule.Scope.IsDetail && !string.IsNullOrWhiteSpace(rule.Scope.Detail)
                     && payload.DetailRows.TryGetValue(rule.Scope.Detail!, out var dRows))
            {
                foreach (var dr in dRows)
                {
                    dr.PendingSerialFields.Remove(rule.Target!);
                }
            }
        }
    }

    /// <summary>
    /// Step 4b：校验必填、长度、精度、唯一性、数据源存在性以及明细最少行数/联合唯一键（失败抛出 400）。
    /// </summary>
    public async Task ValidateConstraintsAsync(
        PageConfig config,
        ValidatedSavePayload payload,
        bool isUpdate,
        long tenantId,
        long? existingHeaderId,
        HashSet<string> headerConversionErrorFields,
        List<ValidationFailure> failures,
        CancellationToken ct,
        bool allowIncompleteDraft = false)
    {
        if (allowIncompleteDraft)
        {
            return;
        }

        var dictCache = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var pageCache = new Dictionary<string, (LcPage? Page, PageConfig? Config)>(StringComparer.Ordinal);

        var headerFields = config.Header?.Fields ?? [];
        foreach (var field in headerFields)
        {
            if (headerConversionErrorFields.Contains(field.Code))
                continue;

            var skipRequired = payload.PendingHeaderSerialFields.Contains(field.Code);
            payload.HeaderValues.TryGetValue(field.Code, out var val);
            await ValidateFieldConstraintsAsync(
                field,
                $"head.{field.Code}",
                val,
                skipRequired,
                tenantId,
                dictCache,
                pageCache,
                failures,
                ct);
        }

        // 单头 Unique 字段跨库校验
        foreach (var field in headerFields.Where(f => f.Unique))
        {
            if (payload.PendingHeaderSerialFields.Contains(field.Code))
                continue;

            if (!payload.HeaderValues.TryGetValue(field.Code, out var val) || IsNullOrEmptyValue(val))
                continue;

            var exists = await CheckHeaderUniqueConflictAsync(
                config,
                field.Code,
                val!,
                tenantId,
                isUpdate ? existingHeaderId : null);

            if (exists)
            {
                failures.Add(new ValidationFailure($"head.{field.Code}", $"{field.Label} '{FormatDisplayValue(val)}' 已存在"));
            }
        }

        // 明细行字段约束、minRows、uniqueBy 与字段级 Unique 校验
        foreach (var detail in config.Details ?? [])
        {
            if (string.Equals(detail.Kind, "record", StringComparison.Ordinal))
                continue;

            var detailRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
            var detailFieldsByCode = (detail.Fields ?? []).ToDictionary(f => f.Code, f => f.Label, StringComparer.Ordinal);

            for (var rIdx = 0; rIdx < detailRows.Count; rIdx++)
            {
                var row = detailRows[rIdx];
                var rowPrefix = $"details.{detail.Code}[{rIdx}]";

                foreach (var field in detail.Fields ?? [])
                {
                    if (row.ConversionErrorFields.Contains(field.Code))
                        continue;

                    var skipRequired = row.PendingSerialFields.Contains(field.Code);
                    row.Values.TryGetValue(field.Code, out var val);
                    await ValidateFieldConstraintsAsync(
                        field,
                        $"{rowPrefix}.{field.Code}",
                        val,
                        skipRequired,
                        tenantId,
                        dictCache,
                        pageCache,
                        failures,
                        ct);
                }
            }

            if (detail.MinRows.HasValue && detail.MinRows.Value > 0 && detailRows.Count < detail.MinRows.Value)
            {
                failures.Add(new ValidationFailure($"details.{detail.Code}", $"{detail.Title}至少需要 {detail.MinRows.Value} 行明细"));
            }

            if (detail.UniqueBy is { Count: > 0 } && detailRows.Count > 1)
            {
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                var uniqueLabels = detail.UniqueBy
                    .Select(code => detailFieldsByCode.TryGetValue(code, out var lbl) ? lbl : code)
                    .ToList();

                for (var rIdx = 0; rIdx < detailRows.Count; rIdx++)
                {
                    var row = detailRows[rIdx];
                    var keyParts = new List<string>(detail.UniqueBy.Count);
                    var anyNonNull = false;

                    foreach (var keyField in detail.UniqueBy)
                    {
                        row.Values.TryGetValue(keyField, out var v);
                        if (!IsNullOrEmptyValue(v))
                        {
                            anyNonNull = true;
                            keyParts.Add(Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty);
                        }
                        else
                        {
                            keyParts.Add("\u0000NULL\u0000");
                        }
                    }

                    if (!anyNonNull)
                        continue;

                    var compositeKey = string.Join("\u0001", keyParts);
                    if (!seenKeys.Add(compositeKey))
                    {
                        failures.Add(new ValidationFailure(
                            $"details.{detail.Code}[{rIdx}].{detail.UniqueBy[0]}",
                            $"{detail.Title}中第 {rIdx + 1} 行 {string.Join("、", uniqueLabels)} 组合重复"));
                    }
                }
            }

            foreach (var field in (detail.Fields ?? []).Where(f => f.Unique))
            {
                var seenColVals = new HashSet<string>(StringComparer.Ordinal);
                for (var rIdx = 0; rIdx < detailRows.Count; rIdx++)
                {
                    var row = detailRows[rIdx];
                    if (row.PendingSerialFields.Contains(field.Code))
                        continue;

                    if (!row.Values.TryGetValue(field.Code, out var val) || IsNullOrEmptyValue(val))
                        continue;

                    var keyStr = Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
                    if (!seenColVals.Add(keyStr))
                    {
                        failures.Add(new ValidationFailure(
                            $"details.{detail.Code}[{rIdx}].{field.Code}",
                            $"{field.Label} '{FormatDisplayValue(val)}' 在{detail.Title}中重复"));
                        continue;
                    }

                    var conflict = await CheckDetailUniqueConflictAsync(
                        config,
                        detail.Code,
                        field.Code,
                        val!,
                        tenantId,
                        row.Id);
                    if (conflict)
                    {
                        failures.Add(new ValidationFailure(
                            $"details.{detail.Code}[{rIdx}].{field.Code}",
                            $"{field.Label} '{FormatDisplayValue(val)}' 已存在"));
                    }
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    internal static Dictionary<string, List<Dictionary<string, object?>>> BuildDetailDicts(ValidatedSavePayload payload)
        => payload.DetailRows.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Select(r => r.Values).ToList(),
            StringComparer.Ordinal);

    internal static Dictionary<string, List<Dictionary<string, object?>>> BuildDetailDictsWithMeta(ValidatedSavePayload payload)
        => payload.DetailRows.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Select(r =>
            {
                var dict = new Dictionary<string, object?>(r.Values, StringComparer.Ordinal);
                if (r.Id is > 0)
                {
                    dict["id"] = r.Id.Value;
                }

                dict["sort"] = r.Sort;
                return dict;
            }).ToList(),
            StringComparer.Ordinal);

    private IReadOnlyDictionary<string, object?> BuildDefaultUserContext(long tenantId)
        => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = currentUser.UserId,
            ["account"] = currentUser.Account,
            ["orgId"] = currentUser.OrgId,
            ["tenantId"] = tenantId
        };

    private static bool IsBlankDetailRow(JsonElement rowEl, DetailTableConfig detail)
    {
        if (rowEl.ValueKind != JsonValueKind.Object)
            return false;

        if (TryGetPropertyIgnoreCase(rowEl, "id", out var idEl)
            && idEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            && TryParseSnowflakeId(idEl, out var parsedId)
            && parsedId > 0)
        {
            return false;
        }

        foreach (var field in detail.Fields ?? [])
        {
            if (TryGetPropertyIgnoreCase(rowEl, field.Code, out var fieldEl) && !IsBlankJsonValue(fieldEl))
                return false;
        }

        return true;
    }

    private static bool IsBlankJsonValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(el.GetString()),
        JsonValueKind.Array => el.GetArrayLength() == 0,
        _ => false
    };

    private static void CopyExistingRecordRows(
        DetailTableConfig detail,
        Dictionary<long, Dictionary<string, object?>> existingDetailMap,
        List<NormalizedDetailRow> targetRows)
    {
        var sortIdx = 1;
        foreach (var (rowId, rowDict) in existingDetailMap.OrderBy(k => k.Key))
        {
            var nr = new NormalizedDetailRow
            {
                Id = rowId,
                Sort = sortIdx++
            };
            foreach (var field in detail.Fields ?? [])
            {
                nr.Values[field.Code] = rowDict.TryGetValue(field.Code, out var v) ? v : null;
            }
            targetRows.Add(nr);
        }
    }

    private static void ValidateUnmodifiedRecordRowsOrThrow(
        DetailTableConfig detail,
        List<JsonElement> submittedElements,
        Dictionary<long, Dictionary<string, object?>> existingDetailMap)
    {
        var seenIds = new HashSet<long>();
        foreach (var rowEl in submittedElements)
        {
            if (rowEl.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(rowEl, "id", out var idEl)
                || !TryParseSnowflakeId(idEl, out var rowId)
                || rowId <= 0
                || !existingDetailMap.TryGetValue(rowId, out var existingRow)
                || !seenIds.Add(rowId))
            {
                throw new BizException("执行记录表不允许手工编辑或删除，请通过业务操作追加", 422, 422);
            }

            foreach (var field in detail.Fields ?? [])
            {
                if (!TryGetPropertyIgnoreCase(rowEl, field.Code, out var rawEl))
                    continue;

                if (!TryConvertFieldValue(field, rawEl, out var submittedVal, out _))
                {
                    throw new BizException("执行记录表不允许手工编辑或删除，请通过业务操作追加", 422, 422);
                }

                existingRow.TryGetValue(field.Code, out var existingVal);
                if (!AreFieldValuesEqual(existingVal, submittedVal))
                {
                    throw new BizException("执行记录表不允许手工编辑或删除，请通过业务操作追加", 422, 422);
                }
            }
        }

        if (seenIds.Count != existingDetailMap.Count)
        {
            throw new BizException("执行记录表不允许手工编辑或删除，请通过业务操作追加", 422, 422);
        }
    }

    private static bool AreFieldValuesEqual(object? a, object? b)
    {
        if (IsNullOrEmptyValue(a) && IsNullOrEmptyValue(b))
            return true;
        if (a is null || b is null)
            return false;
        if (a is decimal da && b is decimal db)
            return da == db;
        if (a is DateTime dta && b is DateTime dtb)
            return dta.ToUniversalTime() == dtb.ToUniversalTime();
        return string.Equals(
            Convert.ToString(a, CultureInfo.InvariantCulture),
            Convert.ToString(b, CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    private async Task ValidateFieldConstraintsAsync(
        FieldConfig field,
        string errorPath,
        object? value,
        bool skipRequired,
        long tenantId,
        Dictionary<string, HashSet<string>> dictCache,
        Dictionary<string, (LcPage? Page, PageConfig? Config)> pageCache,
        List<ValidationFailure> failures,
        CancellationToken ct)
    {
        // 1. 必填校验
        if (field.Required && !skipRequired)
        {
            var isEmpty = value is null
                || (value is string s && (string.IsNullOrWhiteSpace(s) || (field.Control == "multiSelect" && IsEmptyJsonArray(s))));

            if (isEmpty)
            {
                failures.Add(new ValidationFailure(errorPath, $"{field.Label}不能为空"));
                return;
            }
        }

        if (value is null)
            return;

        // 2. 字符串最大长度校验
        if (field.DataType == "string" && value is string strVal)
        {
            var maxLen = field.Length ?? 200;
            if (strVal.Length > maxLen)
            {
                failures.Add(new ValidationFailure(errorPath, $"{field.Label}长度不能超过 {maxLen} 个字符"));
            }
        }

        // 3. decimal 精度与小数位校验
        if (field.DataType == "decimal" && value is decimal decVal)
        {
            var precision = field.Precision ?? 18;
            var scale = field.Scale ?? (field.Precision.HasValue ? 0 : 2);
            if (!IsValidDecimalPrecisionScale(decVal, precision, scale))
            {
                failures.Add(new ValidationFailure(
                    errorPath,
                    $"{field.Label}超出数值范围（总精度不超过 {precision} 位，小数位不超过 {scale} 位）"));
            }
        }

        // 4. 数据源值存在性校验（dict / options / page / entity）
        if (field.Source is not null)
        {
            var sourceType = ResolveSourceType(field.Source);
            if (sourceType == "dict" && !string.IsNullOrWhiteSpace(field.Source.DictCode))
            {
                var dictCode = field.Source.DictCode.Trim();
                if (!dictCache.TryGetValue(dictCode, out var validValues))
                {
                    validValues = await LoadActiveDictValuesAsync(dictCode, tenantId, ct);
                    dictCache[dictCode] = validValues;
                }

                foreach (var itemVal in ExtractCandidateValues(field, value))
                {
                    if (!validValues.Contains(itemVal))
                    {
                        failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 在字典选项中不存在或已停用"));
                        break;
                    }
                }
            }
            else if (sourceType == "options" && field.Source.Options is { Count: > 0 })
            {
                var validOptions = field.Source.Options
                    .Select(o => ExtractJsonScalarAsString(o.Value))
                    .Where(v => v is not null)
                    .Cast<string>()
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var itemVal in ExtractCandidateValues(field, value))
                {
                    if (!validOptions.Contains(itemVal))
                    {
                        failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 不在可选范围内"));
                        break;
                    }
                }
            }
            else if (sourceType == "page" && !string.IsNullOrWhiteSpace(field.Source.PageCode))
            {
                await ValidatePageSourceExistenceAsync(field, errorPath, value, tenantId, pageCache, failures, ct);
            }
            else if (sourceType == "entity" && !string.IsNullOrWhiteSpace(field.Source.Entity))
            {
                await ValidateEntitySourceExistenceAsync(field, errorPath, value, tenantId, failures, ct);
            }
        }
    }

    private async Task ValidatePageSourceExistenceAsync(
        FieldConfig field,
        string errorPath,
        object value,
        long tenantId,
        Dictionary<string, (LcPage? Page, PageConfig? Config)> pageCache,
        List<ValidationFailure> failures,
        CancellationToken ct)
    {
        var pageCode = field.Source!.PageCode!.Trim();
        var valueField = field.Source.ValueField?.Trim();
        if (string.IsNullOrEmpty(valueField))
            return;

        if (!pageCache.TryGetValue(pageCode, out var cached))
        {
            var refPage = await db.Queryable<LcPage>()
                .Where(p => p.Code == pageCode && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
                .FirstAsync(ct);

            PageConfig? refCfg = null;
            if (refPage is not null)
            {
                var ver = await db.Queryable<LcPageVersion>()
                    .Where(v => v.PageId == refPage.Id && v.Version == refPage.PublishedVersion)
                    .FirstAsync(ct);
                if (ver is not null && !string.IsNullOrWhiteSpace(ver.ConfigJson))
                {
                    refCfg = JsonSerializer.Deserialize<PageConfig>(ver.ConfigJson, JsonOptions);
                }
            }

            cached = (refPage, refCfg);
            pageCache[pageCode] = cached;
        }

        if (cached.Page is null || cached.Config is null)
        {
            failures.Add(new ValidationFailure(errorPath, $"{field.Label}关联引用页面不存在或尚未发布"));
            return;
        }

        var targetField = (cached.Config.Header?.Fields ?? [])
            .FirstOrDefault(f => string.Equals(f.Code, valueField, StringComparison.Ordinal));

        if (!string.Equals(valueField, "id", StringComparison.Ordinal) && targetField is null)
        {
            failures.Add(new ValidationFailure(errorPath, $"{field.Label}关联引用字段配置无效"));
            return;
        }

        var refSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(cached.Page.Code, cached.Config, systemSourceRegistry);
        var physicalTable = QuoteIdent(refSchema.PhysicalTable);
        var physicalCol = string.Equals(valueField, "id", StringComparison.Ordinal)
            ? "id"
            : LowCodeTableSchemaHelper.GetPhysicalColumnName(valueField, refSchema.IsSystemStorage, refSchema.SystemFieldCodes);
        var colIdent = QuoteIdent(physicalCol);

        foreach (var itemVal in ExtractCandidateValues(field, value))
        {
            object? queryVal = itemVal;
            if (string.Equals(valueField, "id", StringComparison.Ordinal))
            {
                if (!long.TryParse(itemVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idVal))
                {
                    failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 格式无效"));
                    break;
                }
                queryVal = idVal;
            }
            else if (targetField?.DataType == "int")
            {
                if (!int.TryParse(itemVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                {
                    failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 格式无效"));
                    break;
                }
                queryVal = intVal;
            }
            else if (targetField?.DataType == "decimal")
            {
                if (!decimal.TryParse(itemVal, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal))
                {
                    failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 格式无效"));
                    break;
                }
                queryVal = decVal;
            }

            var sql = $"SELECT COUNT(1) FROM {physicalTable} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {colIdent} = @val";
            var count = await db.Ado.GetIntAsync(sql, new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@val", queryVal)
            });

            if (count == 0)
            {
                failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 在关联单据中不存在"));
                break;
            }
        }
    }

    private async Task ValidateEntitySourceExistenceAsync(
        FieldConfig field,
        string errorPath,
        object value,
        long tenantId,
        List<ValidationFailure> failures,
        CancellationToken ct)
    {
        var entityType = field.Source!.Entity!.Trim().ToLowerInvariant();
        if (entityType is not ("user" or "org" or "post"))
            return;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            foreach (var itemVal in ExtractCandidateValues(field, value))
            {
                if (!long.TryParse(itemVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var entityId) || entityId <= 0)
                {
                    failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 不是有效的实体标识"));
                    break;
                }

                var exists = entityType switch
                {
                    "user" => await db.Queryable<SysUser>()
                        .AnyAsync(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1 && u.Id == entityId, ct),
                    "org" => await db.Queryable<SysOrg>()
                        .AnyAsync(o => o.TenantId == tenantId && !o.IsDeleted && o.Status == 1 && o.Id == entityId, ct),
                    "post" => await db.Queryable<SysPost>()
                        .AnyAsync(p => p.TenantId == tenantId && !p.IsDeleted && p.Status == 1 && p.Id == entityId, ct),
                    _ => false
                };

                if (!exists)
                {
                    failures.Add(new ValidationFailure(errorPath, $"{field.Label}的值 '{itemVal}' 在系统数据中不存在或已停用"));
                    break;
                }
            }
        }
    }

    private async Task<HashSet<string>> LoadActiveDictValuesAsync(
        string dictCode,
        long tenantId,
        CancellationToken ct)
    {
        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.TenantId == tenantId && t.Code == dictCode && t.Status == 1)
            .FirstAsync(ct);

        if (dictType is null)
            return new HashSet<string>(StringComparer.Ordinal);

        var values = await db.Queryable<SysDictData>()
            .Where(d => d.TenantId == tenantId && d.DictTypeId == dictType.Id && d.Status == 1)
            .Select(d => d.Value)
            .ToListAsync(ct);

        return new HashSet<string>(values, StringComparer.Ordinal);
    }

    private async Task<bool> CheckHeaderUniqueConflictAsync(
        PageConfig config,
        string columnCode,
        object value,
        long tenantId,
        long? excludeId)
    {
        var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var table = QuoteIdent(schema.PhysicalTable);
        var col = QuoteIdent(LowCodeTableSchemaHelper.GetPhysicalColumnName(columnCode, schema.IsSystemStorage, schema.SystemFieldCodes));

        var sql = excludeId.HasValue
            ? $"SELECT COUNT(1) FROM {table} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {col} = @val AND \"id\" <> @excludeId"
            : $"SELECT COUNT(1) FROM {table} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {col} = @val";

        var pars = new List<SugarParameter>
        {
            new("@tenantId", tenantId),
            new("@val", value)
        };
        if (excludeId.HasValue)
        {
            pars.Add(new SugarParameter("@excludeId", excludeId.Value));
        }

        var count = await db.Ado.GetIntAsync(sql, pars.ToArray());
        return count > 0;
    }

    private async Task<bool> CheckDetailUniqueConflictAsync(
        PageConfig config,
        string detailCode,
        string columnCode,
        object value,
        long tenantId,
        long? excludeDetailId)
    {
        var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detailCode, config, systemSourceRegistry);
        var table = QuoteIdent(schema.PhysicalTable);
        var col = QuoteIdent(LowCodeTableSchemaHelper.GetPhysicalColumnName(columnCode, schema.IsSystemStorage, schema.SystemFieldCodes));

        var sql = excludeDetailId.HasValue
            ? $"SELECT COUNT(1) FROM {table} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {col} = @val AND \"id\" <> @excludeId"
            : $"SELECT COUNT(1) FROM {table} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {col} = @val";

        var pars = new List<SugarParameter>
        {
            new("@tenantId", tenantId),
            new("@val", value)
        };
        if (excludeDetailId.HasValue)
        {
            pars.Add(new SugarParameter("@excludeId", excludeDetailId.Value));
        }

        var count = await db.Ado.GetIntAsync(sql, pars.ToArray());
        return count > 0;
    }

    private object? ResolveNonSerialDefault(FieldConfig field)
    {
        var defaultType = field.Default?.Type;
        if (string.IsNullOrWhiteSpace(defaultType))
        {
            if (field.Control == "currentUser")
                defaultType = "currentUser";
            else if (field.Control == "currentOrg")
                defaultType = "currentOrg";
        }

        if (string.IsNullOrWhiteSpace(defaultType))
            return null;

        return defaultType switch
        {
            "today" => DateTime.UtcNow.Date,
            "now" => DateTime.UtcNow,
            "currentUser" => ResolveIdForField(field, currentUser.UserId),
            "currentOrg" => ResolveIdForField(field, currentUser.OrgId),
            "const" when field.Default?.Value is { } el
                => TryConvertFieldValue(field, el, out var val, out _) ? val : null,
            _ => null
        };
    }

    private static object? ResolveIdForField(FieldConfig field, long? id)
    {
        if (!id.HasValue || id.Value <= 0)
            return null;

        if (field.DataType == "int")
        {
            return id.Value <= int.MaxValue ? (int)id.Value : null;
        }

        return id.Value.ToString(CultureInfo.InvariantCulture);
    }

    internal static bool TryConvertFieldValue(
        FieldConfig field,
        JsonElement element,
        out object? value,
        out string? errorMessage)
    {
        value = null;
        errorMessage = null;

        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return true;

        if (field.Control == "multiSelect")
        {
            return TryConvertMultiSelect(field.Label, element, out value, out errorMessage);
        }

        switch (field.DataType)
        {
            case "string":
            case "text":
                switch (element.ValueKind)
                {
                    case JsonValueKind.String:
                    {
                        var str = element.GetString();
                        if (string.IsNullOrWhiteSpace(str) && !field.Required && (field.Unique || field.Source is not null))
                        {
                            value = null;
                        }
                        else
                        {
                            value = str;
                        }
                        return true;
                    }
                    case JsonValueKind.Number:
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        value = element.ToString();
                        return true;
                    default:
                        errorMessage = $"{field.Label}格式无效，应为文本";
                        return false;
                }

            case "int":
                switch (element.ValueKind)
                {
                    case JsonValueKind.Number:
                        if (element.TryGetInt32(out var intVal))
                        {
                            value = intVal;
                            return true;
                        }
                        errorMessage = $"{field.Label}必须是有效整数";
                        return false;
                    case JsonValueKind.String:
                    {
                        var s = element.GetString();
                        if (string.IsNullOrWhiteSpace(s))
                            return true;
                        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                        {
                            value = parsedInt;
                            return true;
                        }
                        errorMessage = $"{field.Label}必须是有效整数";
                        return false;
                    }
                    default:
                        errorMessage = $"{field.Label}必须是有效整数";
                        return false;
                }

            case "decimal":
                switch (element.ValueKind)
                {
                    case JsonValueKind.Number:
                        if (element.TryGetDecimal(out var decVal))
                        {
                            value = decVal;
                            return true;
                        }
                        errorMessage = $"{field.Label}必须是有效数字";
                        return false;
                    case JsonValueKind.String:
                    {
                        var s = element.GetString();
                        if (string.IsNullOrWhiteSpace(s))
                            return true;
                        if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
                        {
                            value = parsedDec;
                            return true;
                        }
                        errorMessage = $"{field.Label}必须是有效数字";
                        return false;
                    }
                    default:
                        errorMessage = $"{field.Label}必须是有效数字";
                        return false;
                }

            case "bool":
                switch (element.ValueKind)
                {
                    case JsonValueKind.True:
                        value = true;
                        return true;
                    case JsonValueKind.False:
                        value = false;
                        return true;
                    case JsonValueKind.Number:
                        if (element.TryGetInt32(out var boolNum) && boolNum is 0 or 1)
                        {
                            value = boolNum == 1;
                            return true;
                        }
                        errorMessage = $"{field.Label}必须是有效布尔值";
                        return false;
                    case JsonValueKind.String:
                    {
                        var s = element.GetString()?.Trim();
                        if (string.IsNullOrEmpty(s))
                            return true;
                        if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1")
                        {
                            value = true;
                            return true;
                        }
                        if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0")
                        {
                            value = false;
                            return true;
                        }
                        errorMessage = $"{field.Label}必须是有效布尔值";
                        return false;
                    }
                    default:
                        errorMessage = $"{field.Label}必须是有效布尔值";
                        return false;
                }

            case "date":
                if (element.ValueKind == JsonValueKind.String)
                {
                    var s = element.GetString()?.Trim();
                    if (string.IsNullOrEmpty(s))
                        return true;

                    if (DateOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
                    {
                        value = dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                        return true;
                    }

                    if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                    {
                        value = DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);
                        return true;
                    }
                }
                errorMessage = $"{field.Label}必须是有效日期";
                return false;

            case "datetime":
                if (element.ValueKind == JsonValueKind.String)
                {
                    var s = element.GetString()?.Trim();
                    if (string.IsNullOrEmpty(s))
                        return true;

                    if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                    {
                        value = dt.Kind == DateTimeKind.Local
                            ? dt.ToUniversalTime()
                            : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                        return true;
                    }
                }
                errorMessage = $"{field.Label}必须是有效日期时间";
                return false;

            default:
                value = element.ToString();
                return true;
        }
    }

    private static bool TryConvertMultiSelect(
        string label,
        JsonElement element,
        out object? value,
        out string? errorMessage)
    {
        value = null;
        errorMessage = null;

        if (element.ValueKind == JsonValueKind.Array)
        {
            var items = new List<string>();
            foreach (var item in element.EnumerateArray())
            {
                var str = ExtractJsonScalarAsString(item);
                if (str is null)
                {
                    errorMessage = $"{label}多选项格式无效";
                    return false;
                }
                items.Add(str);
            }

            value = JsonSerializer.Serialize(items, AdminJsonOptions.Default);
            return true;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString()?.Trim();
            if (string.IsNullOrEmpty(raw))
                return true;

            if (raw.StartsWith('['))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<List<string>>(raw, AdminJsonOptions.Default);
                    if (parsed is not null)
                    {
                        value = JsonSerializer.Serialize(parsed, AdminJsonOptions.Default);
                        return true;
                    }
                }
                catch (JsonException)
                {
                    errorMessage = $"{label}多选 JSON 格式无效";
                    return false;
                }
            }

            value = JsonSerializer.Serialize(new[] { raw }, AdminJsonOptions.Default);
            return true;
        }

        errorMessage = $"{label}格式无效，应为多选数组";
        return false;
    }

    private static IEnumerable<string> ExtractCandidateValues(FieldConfig field, object value)
    {
        if (field.Control == "multiSelect" && value is string json && json.StartsWith('['))
        {
            List<string>? items = null;
            try
            {
                items = JsonSerializer.Deserialize<List<string>>(json, AdminJsonOptions.Default);
            }
            catch (JsonException)
            {
                // 忽略解析异常，回退按原值处理
            }

            if (items is not null)
            {
                foreach (var item in items)
                {
                    yield return item;
                }
                yield break;
            }
        }

        var str = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(str))
        {
            yield return str;
        }
    }

    private static bool IsValidDecimalPrecisionScale(decimal val, int precision, int scale)
    {
        if (Math.Round(val, scale, MidpointRounding.AwayFromZero) != val)
            return false;

        var maxIntegerDigits = precision - scale;
        if (maxIntegerDigits < 0)
            return false;

        if (maxIntegerDigits >= 29)
            return true;

        var absTruncated = Math.Truncate(Math.Abs(val));
        var limit = 1m;
        for (var i = 0; i < maxIntegerDigits; i++)
        {
            limit *= 10m;
        }

        return absTruncated < limit;
    }

    private static bool IsEmptyJsonArray(string json)
    {
        if (!json.TrimStart().StartsWith('['))
            return false;

        try
        {
            var list = JsonSerializer.Deserialize<List<string>>(json, AdminJsonOptions.Default);
            return list is null || list.Count == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool IsSerialField(FieldConfig field)
        => string.Equals(field.Control, "serial", StringComparison.Ordinal)
           || string.Equals(field.Default?.Type, "serial", StringComparison.Ordinal);

    internal static bool IsReadOnlyOrHidden(IReadOnlyDictionary<string, string> fieldPermissions, string path)
        => fieldPermissions.TryGetValue(path, out var mode)
           && mode is FieldPermissionMode.Hidden or FieldPermissionMode.ReadOnly;

    internal static bool IsHidden(IReadOnlyDictionary<string, string> fieldPermissions, string path)
        => fieldPermissions.TryGetValue(path, out var mode)
           && mode == FieldPermissionMode.Hidden;

    private static object ResolveIncompleteDraftNotNullFallback(FieldConfig field)
        => field.DataType switch
        {
            "int" => 0,
            "decimal" => 0m,
            "bool" => false,
            _ => string.Empty
        };

    private static string? ResolveSourceType(DataSourceRef source)
    {
        if (!string.IsNullOrWhiteSpace(source.Type))
            return source.Type.Trim();

        if (!string.IsNullOrWhiteSpace(source.DictCode))
            return "dict";

        if (source.Options is { Count: > 0 })
            return "options";

        if (!string.IsNullOrWhiteSpace(source.PageCode))
            return "page";

        if (!string.IsNullOrWhiteSpace(source.Entity))
            return "entity";

        if (!string.IsNullOrWhiteSpace(source.DatasourceCode))
            return "sql";

        return null;
    }

    private static string? ExtractJsonScalarAsString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.ToString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static bool TryParseSnowflakeId(JsonElement el, out long id)
    {
        id = 0;
        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetInt64(out id);

        if (el.ValueKind == JsonValueKind.String)
        {
            var text = el.GetString();
            if (string.IsNullOrWhiteSpace(text))
                return true;
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool IsNullOrEmptyValue(object? value) => value switch
    {
        null => true,
        string s => string.IsNullOrWhiteSpace(s),
        _ => false
    };

    private static string FormatDisplayValue(object? value)
        => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
