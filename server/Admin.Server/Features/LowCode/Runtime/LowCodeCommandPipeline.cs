using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Users.Entities;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码 13 步统一命令管线（Spec §7.13）：
/// 1 幂等 -&gt; 2 加锁与挂起检查 -&gt; 3 参数快照 -&gt; 4 转换与字段校验 -&gt; 5 字段权限裁剪 -&gt;
/// 6 计算规则 -&gt; 7 校验规则与关联单据 -&gt; 8 Before 钩子/领域门禁 -&gt; 9 数据落库与扩展列 -&gt;
/// 10 副作用处理器 -&gt; 11 After 钩子/插件动作 -&gt; 12 变更/操作日志与 Outbox -&gt; 13 提交与幂等快照。
/// </summary>
public sealed class LowCodeCommandPipeline(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IPermissionProvider permissionProvider,
    IFieldPermissionProvider fieldPermissionProvider,
    ILowCodeSerialGenerator serialGenerator,
    IBackgroundLogQueue logQueue,
    ILowCodeRuleEngine ruleEngine,
    IRuleReferenceLoader referenceLoader,
    IParamResolver paramResolver,
    IPageExtensibilityRegistry extensibilityRegistry,
    ILowCodeOptionsService optionsService,
    IEnumerable<ICommandSideEffectHandler> sideEffectHandlers,
    ISystemPageSourceRegistry? systemSourceRegistry = null,
    IOutboxService? outboxService = null,
    ILowCodeChangeLogRecorder? changeLogRecorder = null,
    IServiceProvider? serviceProvider = null,
    IDocTypeRegistry? docTypeRegistry = null,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> FlowHandlers = new(StringComparer.Ordinal)
    {
        "builtin.flow.confirm",
        "builtin.flow.unconfirm",
        "builtin.flow.audit",
        "builtin.flow.unaudit",
        "builtin.flow.reject",
        "builtin.flow.close",
        "builtin.flow.reopen"
    };

    /// <summary>执行新增命令（经过完整 13 步管线）。</summary>
    public async Task<PipelineCommandResult> ExecuteCreateAsync(
        string pageCode,
        JsonElement body,
        RuntimeCreateOptions options,
        Func<string, long, Task<Dictionary<string, object?>>> loadByIdAsync,
        CancellationToken ct = default)
    {
        var (userId, tenantId, orgId, userContext) = await RequireAuthContextAsync(ct);
        if (!options.SkipPermissionCheck)
        {
            await EnsureActionPermissionAsync(userId, tenantId, pageCode, "create", ct);
        }

        var (page, config) = await LoadPublishedPageAsync(pageCode, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var systemWriter = ResolveSystemWriterIfNeeded(config);

        // Step 1：幂等检查
        var replay = await TryReplayIdempotentAsync(
            tenantId,
            userId,
            pageCode,
            "create",
            options.IdempotencyKey,
            options.BizDedupKey,
            ct);
        if (replay is not null)
        {
            return replay;
        }

        long createdId = 0;
        string? docNo = null;
        Dictionary<string, object?>? createdRecord = null;
        var pendingDiffLogs = new List<DiffLogEntry>();
        var pendingOpLogs = new List<OpLogEntry>();

        try
        {
            await ExecuteWithLockAsync(options.UseExistingTransaction, async () =>
            {
                // Step 2：若关联上游单据则按序锁定上游单头行
                if (options.SourceLink is { FromId: > 0 } srcLink && !string.IsNullOrWhiteSpace(srcLink.FromPage))
                {
                    var srcTable = await ResolveHeaderTableNameByPageCodeAsync(srcLink.FromPage, ct);
                    if (!string.IsNullOrEmpty(srcTable))
                    {
                        await dbLockManager.LockRowsAsync(db, srcTable, [srcLink.FromId], ct);
                    }
                }

                // Step 3：参数快照
                var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);

                var validator = CreateValidator();
                var failures = new List<ValidationFailure>();
                var transitionState = TransitionRuntimeExecutionScope.Current;
                var allowIncompleteDraft = transitionState?.AllowIncompleteDraft == true;
                var writebackProtectedPaths = await TransitionMetadataHelper.LoadWritebackProtectedPathsAsync(db, pageCode, ct);

                // Step 4a + 5a：空白行剔除、record 保护、类型转换与权限/流水号/流转回写槽位裁剪
                var payload = validator.NormalizeAndCrop(
                    config,
                    body,
                    isUpdate: false,
                    existingHeaderValues: null,
                    existingDetailsByTable: null,
                    fieldPermissions,
                    failures,
                    out var headerConversionErrorFields,
                    writebackProtectedPaths,
                    allowIncompleteDraft);

                // Step 5b：Source.Fill 回填核验
                if (!allowIncompleteDraft)
                {
                    await validator.VerifySourceFillAsync(config, payload, ct);
                }

                // Step 6：Compute 计算规则
                var ruleCtx = await validator.BuildRuleEvalContextAsync(
                    config,
                    payload.HeaderValues,
                    LowCodeRuntimeValidator.BuildDetailDicts(payload),
                    paramSnapshot,
                    tenantId,
                    recordId: null,
                    docStatus: 0,
                    userContext,
                    ct);
                validator.ApplyComputeRules(config, payload, ruleCtx);

                // Step 4b：字段约束与唯一性/数据源存在性校验（400）
                await validator.ValidateConstraintsAsync(
                    config,
                    payload,
                    isUpdate: false,
                    tenantId,
                    existingHeaderId: null,
                    headerConversionErrorFields,
                    failures,
                    ct,
                    allowIncompleteDraft);

                EnsureWarehouseWriteAccess(payload);

                // Step 7：validate（400/422/warn）与 requireLinked（422）
                if (!allowIncompleteDraft)
                {
                    var evalCtx = await validator.BuildRuleEvalContextAsync(
                        config,
                        payload.HeaderValues,
                        LowCodeRuntimeValidator.BuildDetailDicts(payload),
                        paramSnapshot,
                        tenantId,
                        recordId: null,
                        docStatus: 0,
                        userContext,
                        ct);
                    await EvaluateStageRulesAndLinksAsync(
                        pageCode,
                        config,
                        evalCtx,
                        stage: "save",
                        trigger: "save",
                        options.AcknowledgedWarnings,
                        options.SourceLink,
                        tenantId,
                        userId,
                        pendingOpLogs,
                        ct);
                }

                // Step 8：BeforeSaveAsync / 领域门禁
                var newId = SnowFlakeSingle.Instance.NextId();
                var pageHandlers = extensibilityRegistry.GetHandlers(pageCode);
                var detailRowDicts = LowCodeRuntimeValidator.BuildDetailDicts(payload);

                if (systemWriter is not null)
                {
                    await systemWriter.ValidateGatesAsync(new SystemWriteContext
                    {
                        PageCode = pageCode,
                        SourceCode = config.Basic.SystemSource!,
                        TenantId = tenantId,
                        UserId = userId,
                        IsUpdate = false,
                        RecordId = 0,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = LowCodeRuntimeValidator.BuildDetailDictsWithMeta(payload),
                        SourceLink = options.SourceLink
                    }, ct);
                }
                else
                {
                    var saveCtx = new PageSaveContext
                    {
                        PageCode = pageCode,
                        IsUpdate = false,
                        HeaderId = newId,
                        TenantId = tenantId,
                        UserId = userId,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = detailRowDicts
                    };
                    foreach (var handler in pageHandlers)
                    {
                        await handler.BeforeSaveAsync(saveCtx, ct);
                    }
                }

                // Step 9：生成流水号、初始化业务状态、数据落库（auto / system + ext_*）、关联写入与 autoAudit
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                await GenerateSerialFieldsAsync(pageCode, config, headerSchema, payload, tenantId, userId, ct);
                InitializeStatusFields(config, payload.HeaderValues);

                var insertedDetails = new List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row, int RowNo)>();
                if (systemWriter is not null)
                {
                    createdId = await systemWriter.SaveAsync(new SystemWriteContext
                    {
                        PageCode = pageCode,
                        SourceCode = config.Basic.SystemSource!,
                        TenantId = tenantId,
                        UserId = userId,
                        IsUpdate = false,
                        RecordId = 0,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = LowCodeRuntimeValidator.BuildDetailDictsWithMeta(payload),
                        SourceLink = options.SourceLink
                    }, ct);

                    await PersistSystemExtensionColumnsAsync(config, createdId, tenantId, payload);
                }
                else
                {
                    createdId = newId;
                    insertedDetails = await InsertAutoHeaderAndDetailsAsync(pageCode, config, createdId, payload, tenantId, orgId, userId, now);
                }

                if (options.SourceLink is { FromId: > 0 } sl && !string.IsNullOrWhiteSpace(sl.FromPage))
                {
                    await InsertSourceDocLinksAsync(sl, pageCode, config, createdId, tenantId, orgId, ct);
                }

                // 处理 autoAudit（bool 或 { param: "..." }）
                var autoAudited = false;
                if (!allowIncompleteDraft
                    && LowCodeTableSchemaHelper.IsAuditEnabled(config)
                    && await ResolveAutoAuditAsync(config, paramSnapshot, ct))
                {
                    autoAudited = true;
                    if (systemWriter is not null)
                    {
                        var records = await LoadRawHeadersByIdsAsync(config, [createdId], tenantId, userId);
                        await systemWriter.ChangeStatusAsync(new SystemStatusContext
                        {
                            PageCode = pageCode,
                            SourceCode = config.Basic.SystemSource!,
                            TenantId = tenantId,
                            UserId = userId,
                            Action = "confirm",
                            Config = config,
                            Db = db,
                            Ids = [createdId],
                            Records = records
                        }, ct);
                        records = await LoadRawHeadersByIdsAsync(config, [createdId], tenantId, userId);
                        await systemWriter.ChangeStatusAsync(new SystemStatusContext
                        {
                            PageCode = pageCode,
                            SourceCode = config.Basic.SystemSource!,
                            TenantId = tenantId,
                            UserId = userId,
                            Action = "audit",
                            Config = config,
                            Db = db,
                            Ids = [createdId],
                            Records = records
                        }, ct);
                    }
                    else
                    {
                        // 决策 #88：保存即审核（autoAudit）豁免禁自审，仅手工审核路径拦截制单人自审
                        var hdrTable = QuoteIdent(headerSchema.PhysicalTable);
                        await db.Ado.ExecuteCommandAsync(
                            $"UPDATE {hdrTable} SET \"doc_status\" = 2, \"confirmed_by\" = @userId, \"confirmed_at\" = @now, " +
                            "\"audited_by\" = @userId, \"audited_at\" = @now, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1 " +
                            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                            new[]
                            {
                                new SugarParameter("@userId", userId),
                                new SugarParameter("@now", now),
                                new SugarParameter("@id", createdId),
                                new SugarParameter("@tenantId", tenantId)
                            });
                    }
                }

                // 处理 statusFields 按 When 自动推进
                await EvaluateStatusFieldWhenTransitionsAsync(
                    page,
                    config,
                    headerSchema,
                    createdId,
                    tenantId,
                    userId,
                    orgId,
                    payload.HeaderValues,
                    detailRowDicts,
                    paramSnapshot,
                    userContext,
                    pendingOpLogs,
                    ct);

                docNo = ExtractDocNo(config, payload.HeaderValues);

                // Step 10：副作用处理器
                var sideEffectCtx = new CommandPipelineContext
                {
                    CommandType = "create",
                    PageCode = pageCode,
                    TenantId = tenantId,
                    UserId = userId,
                    OrgId = orgId,
                    OperatorAccount = currentUser.Account ?? transitionState?.ActorAccount,
                    Page = page,
                    Config = config,
                    Db = db,
                    RecordId = createdId,
                    Ids = [createdId],
                    HeaderValues = payload.HeaderValues,
                    DetailRows = detailRowDicts,
                    FromStatus = autoAudited ? DocStatus.Draft : null,
                    ToStatus = autoAudited ? DocStatus.Audited : null,
                    Reason = transitionState?.OverrideReason,
                    SourceLink = options.SourceLink,
                    ParamSnapshot = paramSnapshot
                };
                await ExecuteSideEffectsAsync(sideEffectCtx, ct);
                pendingDiffLogs.AddRange(sideEffectCtx.PendingDiffLogs);
                if (transitionState is { PendingOpLogs.Count: > 0 })
                {
                    pendingOpLogs.AddRange(transitionState.PendingOpLogs);
                    transitionState.PendingOpLogs.Clear();
                }

                // Step 11：AfterSaveAsync
                if (systemWriter is null && pageHandlers.Count > 0)
                {
                    var saveCtx = new PageSaveContext
                    {
                        PageCode = pageCode,
                        IsUpdate = false,
                        HeaderId = createdId,
                        TenantId = tenantId,
                        UserId = userId,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = detailRowDicts
                    };
                    foreach (var handler in pageHandlers)
                    {
                        await handler.AfterSaveAsync(saveCtx, ct);
                    }
                }

                // Step 12：变更日志与 Outbox
                var batchId = string.IsNullOrWhiteSpace(options.BatchId) ? Guid.NewGuid().ToString("N") : options.BatchId!;
                if (changeLogRecorder is not null)
                {
                    var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                    var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                    var changeLogEntries = new List<LcChangeLog>();

                    var headerChanges = changeLogRecorder.BuildFieldChanges(
                        config.Header?.Fields ?? [], "header", null, payload.HeaderValues, "Insert", dictLabelMaps);
                    changeLogEntries.Add(BuildChangeLogEntity(
                        page, tenantId, createdId, batchId, "header", "单头", null, options.ActionName, "Insert",
                        headerChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));

                    foreach (var (detail, detailId, row, rowNo) in insertedDetails)
                    {
                        var detailChanges = changeLogRecorder.BuildFieldChanges(
                            detail.Fields ?? [], $"details.{detail.Code}", null, row.Values, "Insert", dictLabelMaps, rowNo);
                        changeLogEntries.Add(BuildChangeLogEntity(
                            page, tenantId, createdId, batchId, detail.Code,
                            string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title,
                            detailId.ToString(CultureInfo.InvariantCulture), options.ActionName, "Insert",
                            detailChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                    }

                    if (autoAudited)
                    {
                        changeLogEntries.Add(BuildChangeLogEntity(
                            page, tenantId, createdId, batchId, "header", "单头", null, "保存即审核", "Status",
                            [changeLogRecorder.BuildStatusChangeItem(0, 2)], userId, currentUser.Account ?? string.Empty, operatorName, now));
                    }

                    await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
                }

                pendingDiffLogs.Add(new DiffLogEntry
                {
                    TableName = headerSchema.PhysicalTable,
                    PrimaryKey = createdId.ToString(CultureInfo.InvariantCulture),
                    DiffType = "Insert",
                    OperatorAccount = currentUser.Account,
                    AfterJson = JsonSerializer.Serialize(payload.HeaderValues, JsonOptions),
                    OperatorId = userId,
                    TenantId = tenantId,
                    CreatedAt = now
                });

                foreach (var (detail, detailId, row, _) in insertedDetails)
                {
                    var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
                    pendingDiffLogs.Add(new DiffLogEntry
                    {
                        TableName = dSchema.PhysicalTable,
                        PrimaryKey = detailId.ToString(CultureInfo.InvariantCulture),
                        DiffType = "Insert",
                        OperatorAccount = currentUser.Account,
                        AfterJson = JsonSerializer.Serialize(row.Values, JsonOptions),
                        OperatorId = userId,
                        TenantId = tenantId,
                        CreatedAt = now
                    });
                }

                await EnqueuePendingOutboxAsync(sideEffectCtx.PendingOutboxMessages, ct);

                // Step 13（事务内）：读取返回体并保存幂等快照
                createdRecord = await loadByIdAsync(pageCode, createdId);
                await SaveIdempotentSnapshotAsync(
                    tenantId,
                    orgId,
                    userId,
                    pageCode,
                    "create",
                    options.IdempotencyKey,
                    options.BizDedupKey,
                    createdRecord,
                    now,
                    ct);
            }, ct);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new BizException("数据违反唯一性或非空约束，保存失败");
        }

        FlushQueuedLogs(options.UseExistingTransaction, options.ExternalDiffLogs, pendingDiffLogs, pendingOpLogs);

        return new PipelineCommandResult
        {
            Data = createdRecord,
            RecordId = createdId,
            DocNo = docNo,
            Duplicated = false
        };
    }

    /// <summary>执行修改命令（经过完整 13 步管线）。</summary>
    public async Task<PipelineCommandResult> ExecuteUpdateAsync(
        string pageCode,
        long id,
        JsonElement body,
        string? idempotencyKey,
        string? bizDedupKey,
        IReadOnlyList<string>? acknowledgedWarnings,
        Func<string, long, Task<Dictionary<string, object?>>> loadByIdAsync,
        CancellationToken ct = default)
    {
        var (userId, tenantId, orgId, userContext) = await RequireAuthContextAsync(ct);
        await EnsureActionPermissionAsync(userId, tenantId, pageCode, "update", ct);

        var (page, config) = await LoadPublishedPageAsync(pageCode, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var systemWriter = ResolveSystemWriterIfNeeded(config);

        // Step 1：幂等检查
        var replay = await TryReplayIdempotentAsync(tenantId, userId, pageCode, "update", idempotencyKey, bizDedupKey, ct);
        if (replay is not null)
        {
            return replay;
        }

        if (!TryExtractExpectedVersion(body, out var expectedVersion))
        {
            throw new BizException("编辑单据必须提供乐观锁版本号 version", 400, 400);
        }

        Dictionary<string, object?>? updatedRecord = null;
        string? docNo = null;
        var pendingDiffLogs = new List<DiffLogEntry>();
        var pendingOpLogs = new List<OpLogEntry>();

        try
        {
            await ExecuteWithLockAsync(useExistingTransaction: false, async () =>
            {
                // Step 2：加锁、乐观并发版本校验与挂起检查
                await dbLockManager.LockRowsAsync(db, headerSchema.PhysicalTable, [id], ct);

                var rawHeader = await LoadRawHeaderRowAsync(config, id, tenantId, userId)
                    ?? throw new BizException("单据记录不存在或无权访问", 404, 404);

                var currentVersion = LowCodeTableSchemaHelper.ReadRecordVersion(rawHeader);
                if (currentVersion != expectedVersion)
                {
                    throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
                }

                var editActionCfg = config.Actions.FirstOrDefault(a =>
                    string.Equals(a.Handler, "builtin.edit", StringComparison.OrdinalIgnoreCase));
                await EnsureNotHeldIfBlockedAsync(pageCode, [id], tenantId, editActionCfg?.BlockedWhenHeld == true, ct);

                if (LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource) && systemWriter is null)
                {
                    var docStatus = ReadIntColumn(rawHeader, "doc_status", 0);
                    if (docStatus != 0)
                    {
                        throw new BizException("仅待确认（草稿）状态的单据允许修改，请先取消确认或反审核", 422, 422);
                    }
                }

                // 加载已有单头与明细数据
                var existingHeaderValues = ReadTypedHeaderValues(config, rawHeader);
                var existingDetailMap = new Dictionary<string, Dictionary<long, Dictionary<string, object?>>>(StringComparer.Ordinal);
                foreach (var detail in config.Details ?? [])
                {
                    var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
                    var rawRows = await LoadRawDetailRowsAsync(config, detail.Code, id, tenantId);
                    var rowMap = new Dictionary<long, Dictionary<string, object?>>();
                    foreach (var rawRow in rawRows)
                    {
                        var dId = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture);
                        rowMap[dId] = ReadTypedDetailRow(detail, dSchema, rawRow);
                    }
                    existingDetailMap[detail.Code] = rowMap;
                }

                // Step 3：参数快照
                var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);

                var validator = CreateValidator();
                var failures = new List<ValidationFailure>();
                var writebackProtectedPaths = await TransitionMetadataHelper.LoadWritebackProtectedPathsAsync(db, pageCode, ct);

                // Step 4a + 5a：归一化与权限/流转回写槽位裁剪
                var payload = validator.NormalizeAndCrop(
                    config,
                    body,
                    isUpdate: true,
                    existingHeaderValues,
                    existingDetailMap,
                    fieldPermissions,
                    failures,
                    out var headerConversionErrorFields,
                    writebackProtectedPaths);

                foreach (var sf in config.StatusFields ?? [])
                {
                    if (existingHeaderValues.TryGetValue(sf.Code, out var existingSfVal) && !IsNullOrEmptyObj(existingSfVal))
                    {
                        payload.HeaderValues[sf.Code] = existingSfVal;
                    }
                    else if (IsNullOrEmptyObj(payload.HeaderValues.GetValueOrDefault(sf.Code)) && !string.IsNullOrWhiteSpace(sf.Initial))
                    {
                        payload.HeaderValues[sf.Code] = sf.Initial;
                    }
                }

                // Step 5b：Source.Fill 核验
                await validator.VerifySourceFillAsync(config, payload, ct);

                // Step 6：Compute 计算规则
                var curDocStatus = LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource)
                    ? ReadIntColumn(rawHeader, "doc_status", 0)
                    : 0;
                var ruleCtx = await validator.BuildRuleEvalContextAsync(
                    config,
                    payload.HeaderValues,
                    LowCodeRuntimeValidator.BuildDetailDicts(payload),
                    paramSnapshot,
                    tenantId,
                    recordId: id,
                    docStatus: curDocStatus,
                    userContext,
                    ct);
                validator.ApplyComputeRules(config, payload, ruleCtx);

                // Step 4b：字段约束与唯一性/数据源存在性校验（400）
                await validator.ValidateConstraintsAsync(
                    config,
                    payload,
                    isUpdate: true,
                    tenantId,
                    existingHeaderId: id,
                    headerConversionErrorFields,
                    failures,
                    ct);

                EnsureWarehouseWriteAccess(payload);

                // Step 7：validate 与 requireLinked
                var evalCtx = await validator.BuildRuleEvalContextAsync(
                    config,
                    payload.HeaderValues,
                    LowCodeRuntimeValidator.BuildDetailDicts(payload),
                    paramSnapshot,
                    tenantId,
                    recordId: id,
                    docStatus: curDocStatus,
                    userContext,
                    ct);
                await EvaluateStageRulesAndLinksAsync(
                    pageCode,
                    config,
                    evalCtx,
                    stage: "save",
                    trigger: "save",
                    acknowledgedWarnings,
                    sourceLink: null,
                    tenantId,
                    userId,
                    pendingOpLogs,
                    ct);

                // Step 8：BeforeSaveAsync / 领域门禁
                var pageHandlers = extensibilityRegistry.GetHandlers(pageCode);
                var detailRowDicts = LowCodeRuntimeValidator.BuildDetailDicts(payload);
                if (systemWriter is not null)
                {
                    await systemWriter.ValidateGatesAsync(new SystemWriteContext
                    {
                        PageCode = pageCode,
                        SourceCode = config.Basic.SystemSource!,
                        TenantId = tenantId,
                        UserId = userId,
                        IsUpdate = true,
                        RecordId = id,
                        ExpectedVersion = expectedVersion,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = LowCodeRuntimeValidator.BuildDetailDictsWithMeta(payload)
                    }, ct);
                }
                else
                {
                    var saveCtx = new PageSaveContext
                    {
                        PageCode = pageCode,
                        IsUpdate = true,
                        HeaderId = id,
                        TenantId = tenantId,
                        UserId = userId,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = detailRowDicts
                    };
                    foreach (var handler in pageHandlers)
                    {
                        await handler.BeforeSaveAsync(saveCtx, ct);
                    }
                }

                // Step 9：落库与扩展列
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                await GenerateSerialFieldsAsync(pageCode, config, headerSchema, payload, tenantId, userId, ct);

                var insertedDetails = new List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row, int RowNo)>();
                if (systemWriter is not null)
                {
                    await systemWriter.SaveAsync(new SystemWriteContext
                    {
                        PageCode = pageCode,
                        SourceCode = config.Basic.SystemSource!,
                        TenantId = tenantId,
                        UserId = userId,
                        IsUpdate = true,
                        RecordId = id,
                        ExpectedVersion = expectedVersion,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = LowCodeRuntimeValidator.BuildDetailDictsWithMeta(payload)
                    }, ct);

                    await PersistSystemExtensionColumnsAsync(config, id, tenantId, payload);
                }
                else
                {
                    insertedDetails = await UpdateAutoHeaderAndDetailsAsync(pageCode, config, id, payload, tenantId, orgId, userId, now);
                }

                await EvaluateStatusFieldWhenTransitionsAsync(
                    page,
                    config,
                    headerSchema,
                    id,
                    tenantId,
                    userId,
                    orgId,
                    payload.HeaderValues,
                    detailRowDicts,
                    paramSnapshot,
                    userContext,
                    pendingOpLogs,
                    ct);

                docNo = ExtractDocNo(config, payload.HeaderValues);

                // Step 10：副作用
                var updateTransitionState = TransitionRuntimeExecutionScope.Current;
                var sideEffectCtx = new CommandPipelineContext
                {
                    CommandType = "update",
                    PageCode = pageCode,
                    TenantId = tenantId,
                    UserId = userId,
                    OrgId = orgId,
                    OperatorAccount = currentUser.Account ?? updateTransitionState?.ActorAccount,
                    Page = page,
                    Config = config,
                    Db = db,
                    RecordId = id,
                    Ids = [id],
                    HeaderValues = payload.HeaderValues,
                    BeforeHeaderRow = rawHeader,
                    DetailRows = detailRowDicts,
                    BeforeDetailRows = existingDetailMap.ToDictionary(
                        k => k.Key, k => k.Value.Values.ToList(), StringComparer.Ordinal),
                    Reason = updateTransitionState?.OverrideReason,
                    ParamSnapshot = paramSnapshot
                };
                await ExecuteSideEffectsAsync(sideEffectCtx, ct);
                pendingDiffLogs.AddRange(sideEffectCtx.PendingDiffLogs);
                if (updateTransitionState is { PendingOpLogs.Count: > 0 })
                {
                    pendingOpLogs.AddRange(updateTransitionState.PendingOpLogs);
                    updateTransitionState.PendingOpLogs.Clear();
                }

                // Step 11：AfterSaveAsync
                if (systemWriter is null && pageHandlers.Count > 0)
                {
                    var saveCtx = new PageSaveContext
                    {
                        PageCode = pageCode,
                        IsUpdate = true,
                        HeaderId = id,
                        TenantId = tenantId,
                        UserId = userId,
                        Config = config,
                        Db = db,
                        HeaderValues = payload.HeaderValues,
                        DetailRows = detailRowDicts
                    };
                    foreach (var handler in pageHandlers)
                    {
                        await handler.AfterSaveAsync(saveCtx, ct);
                    }
                }

                // Step 12：变更日志与 Outbox
                var batchId = Guid.NewGuid().ToString("N");
                if (changeLogRecorder is not null)
                {
                    var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                    var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                    var changeLogEntries = new List<LcChangeLog>();

                    var headerChanges = changeLogRecorder.BuildFieldChanges(
                        config.Header?.Fields ?? [], "header", existingHeaderValues, payload.HeaderValues, "Update", dictLabelMaps);
                    if (headerChanges.Count > 0)
                    {
                        changeLogEntries.Add(BuildChangeLogEntity(
                            page, tenantId, id, batchId, "header", "单头", null, "编辑", "Update",
                            headerChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                    }

                    foreach (var detail in config.Details ?? [])
                    {
                        if (string.Equals(detail.Kind, "record", StringComparison.Ordinal))
                            continue;

                        var detailTitle = string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title;
                        var detailFields = detail.Fields ?? [];
                        var existingMap = existingDetailMap.GetValueOrDefault(detail.Code) ?? [];

                        var deletedIds = payload.DeletedDetailIds.GetValueOrDefault(detail.Code) ?? [];
                        var delRowNo = 1;
                        foreach (var delId in deletedIds)
                        {
                            if (!existingMap.TryGetValue(delId, out var beforeTyped))
                                continue;
                            var delChanges = changeLogRecorder.BuildFieldChanges(
                                detailFields, $"details.{detail.Code}", beforeTyped, null, "Delete", dictLabelMaps, delRowNo++);
                            changeLogEntries.Add(BuildChangeLogEntity(
                                page, tenantId, id, batchId, detail.Code, detailTitle,
                                delId.ToString(CultureInfo.InvariantCulture), "编辑", "Delete",
                                delChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                        }

                        var submittedRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
                        for (var rIdx = 0; rIdx < submittedRows.Count; rIdx++)
                        {
                            var row = submittedRows[rIdx];
                            if (!row.Id.HasValue || !existingMap.TryGetValue(row.Id.Value, out var beforeTyped))
                                continue;

                            var updChanges = changeLogRecorder.BuildFieldChanges(
                                detailFields, $"details.{detail.Code}", beforeTyped, row.Values, "Update", dictLabelMaps, rIdx + 1);
                            if (updChanges.Count > 0)
                            {
                                changeLogEntries.Add(BuildChangeLogEntity(
                                    page, tenantId, id, batchId, detail.Code, detailTitle,
                                    row.Id.Value.ToString(CultureInfo.InvariantCulture), "编辑", "Update",
                                    updChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                            }
                        }
                    }

                    foreach (var (detail, newDetailId, row, rowNo) in insertedDetails)
                    {
                        var detailTitle = string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title;
                        var insChanges = changeLogRecorder.BuildFieldChanges(
                            detail.Fields ?? [], $"details.{detail.Code}", null, row.Values, "Insert", dictLabelMaps, rowNo);
                        changeLogEntries.Add(BuildChangeLogEntity(
                            page, tenantId, id, batchId, detail.Code, detailTitle,
                            newDetailId.ToString(CultureInfo.InvariantCulture), "编辑", "Insert",
                            insChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                    }

                    await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
                }

                pendingDiffLogs.Add(new DiffLogEntry
                {
                    TableName = headerSchema.PhysicalTable,
                    PrimaryKey = id.ToString(CultureInfo.InvariantCulture),
                    DiffType = "Update",
                    OperatorAccount = currentUser.Account,
                    BeforeJson = JsonSerializer.Serialize(existingHeaderValues, JsonOptions),
                    AfterJson = JsonSerializer.Serialize(payload.HeaderValues, JsonOptions),
                    OperatorId = userId,
                    TenantId = tenantId,
                    CreatedAt = now
                });

                await EnqueuePendingOutboxAsync(sideEffectCtx.PendingOutboxMessages, ct);

                // Step 13：读取返回体并保存幂等快照
                updatedRecord = await loadByIdAsync(pageCode, id);
                await SaveIdempotentSnapshotAsync(
                    tenantId,
                    orgId,
                    userId,
                    pageCode,
                    "update",
                    idempotencyKey,
                    bizDedupKey,
                    updatedRecord,
                    now,
                    ct);
            }, ct);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new BizException("数据违反唯一性或非空约束，保存失败");
        }

        FlushQueuedLogs(useExistingTransaction: false, externalDiffLogs: null, pendingDiffLogs, pendingOpLogs);

        return new PipelineCommandResult
        {
            Data = updatedRecord,
            RecordId = id,
            DocNo = docNo,
            Duplicated = false
        };
    }

    /// <summary>执行批量软删除命令（经过完整 13 步管线）。</summary>
    public async Task<PipelineCommandResult> ExecuteDeleteAsync(
        string pageCode,
        RuntimeBatchDeleteRequest request,
        string? idempotencyKey,
        string? bizDedupKey,
        IReadOnlyList<string>? acknowledgedWarnings,
        CancellationToken ct = default)
    {
        var ids = (request.Ids ?? []).Where(x => x > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            throw new BizException("请至少选择一条要删除的记录", 400, 400);
        }

        var (userId, tenantId, orgId, userContext) = await RequireAuthContextAsync(ct);
        await EnsureActionPermissionAsync(userId, tenantId, pageCode, "delete", ct);

        var (page, config) = await LoadPublishedPageAsync(pageCode, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var systemWriter = ResolveSystemWriterIfNeeded(config);

        var replay = await TryReplayIdempotentAsync(tenantId, userId, pageCode, "delete", idempotencyKey, bizDedupKey, ct);
        if (replay is not null)
        {
            return replay;
        }

        var pendingDiffLogs = new List<DiffLogEntry>();
        var pendingOpLogs = new List<OpLogEntry>();

        await ExecuteWithLockAsync(useExistingTransaction: false, async () =>
        {
            // Step 2：按序锁定、存在性与挂起检查
            await dbLockManager.LockRowsAsync(db, headerSchema.PhysicalTable, ids, ct);
            var records = await LoadRawHeadersByIdsAsync(config, ids, tenantId, userId);
            if (records.Count != ids.Count)
            {
                throw new BizException("部分待删除记录不存在或无权操作", 404, 404);
            }

            var delActionCfg = config.Actions.FirstOrDefault(a =>
                string.Equals(a.Handler, "builtin.delete", StringComparison.OrdinalIgnoreCase));
            await EnsureNotHeldIfBlockedAsync(pageCode, ids, tenantId, delActionCfg?.BlockedWhenHeld ?? true, ct);

            if (LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource) && systemWriter is null)
            {
                foreach (var rec in records)
                {
                    if (ReadIntColumn(rec, "doc_status", 0) != 0)
                    {
                        throw new BizException("仅待确认（草稿）状态的单据允许删除，请先取消确认或反审核", 422, 422);
                    }
                }
            }

            // Step 3：参数快照
            var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);

            // 加载待删明细以便写异动日志
            var deletedDetailsByTable = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
            foreach (var detail in config.Details ?? [])
            {
                deletedDetailsByTable[detail.Code] = await LoadRawDetailRowsByHeaderIdsAsync(config, detail.Code, ids, tenantId);
            }

            // Step 7：delete 阶段规则与关联校验
            var validator = CreateValidator();
            foreach (var rec in records)
            {
                var recId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                var typedHeader = ReadTypedHeaderValues(config, rec);
                var typedDetails = await LoadTypedDetailsAsync(config, recId, tenantId);
                var evalCtx = await validator.BuildRuleEvalContextAsync(
                    config,
                    typedHeader,
                    typedDetails,
                    paramSnapshot,
                    tenantId,
                    recId,
                    LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource) ? ReadIntColumn(rec, "doc_status", 0) : 0,
                    userContext,
                    ct);
                await EvaluateStageRulesAndLinksAsync(
                    pageCode, config, evalCtx, "delete", trigger: null, acknowledgedWarnings, null, tenantId, userId, pendingOpLogs, ct);
            }

            // Step 8：BeforeDeleteAsync
            var pageHandlers = extensibilityRegistry.GetHandlers(pageCode);
            if (systemWriter is null && pageHandlers.Count > 0)
            {
                var delCtx = new PageDeleteContext
                {
                    PageCode = pageCode,
                    Ids = ids,
                    Records = records,
                    TenantId = tenantId,
                    UserId = userId,
                    Config = config,
                    Db = db
                };
                foreach (var handler in pageHandlers)
                {
                    await handler.BeforeDeleteAsync(delCtx, ct);
                }
            }

            // Step 9：上游引用保护 + 软删除
            await EnsureNoActiveDownstreamLinksAsync(pageCode, ids, tenantId, "删除", ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (systemWriter is not null)
            {
                await systemWriter.DeleteAsync(new SystemDeleteContext
                {
                    PageCode = pageCode,
                    SourceCode = config.Basic.SystemSource!,
                    TenantId = tenantId,
                    UserId = userId,
                    Config = config,
                    Db = db,
                    Ids = ids,
                    Records = records
                }, ct);
            }
            else
            {
                await SoftDeleteAutoRecordsAsync(pageCode, config, ids, tenantId, userId, now);
            }

            await db.Updateable<LcDocLink>()
                .SetColumns(l => l.IsActive == false)
                .Where(l => l.TenantId == tenantId && l.ToPage == pageCode && ids.Contains(l.ToId) && l.IsActive)
                .ExecuteCommandAsync(ct);

            // Step 10：副作用
            var sideEffectCtx = new CommandPipelineContext
            {
                CommandType = "delete",
                PageCode = pageCode,
                TenantId = tenantId,
                UserId = userId,
                OperatorAccount = currentUser.Account,
                Page = page,
                Config = config,
                Db = db,
                RecordId = ids[0],
                Ids = ids,
                ParamSnapshot = paramSnapshot
            };
            await ExecuteSideEffectsAsync(sideEffectCtx, ct);
            pendingDiffLogs.AddRange(sideEffectCtx.PendingDiffLogs);

            // Step 12：变更日志与 Outbox
            var batchIdByHeaderId = new Dictionary<long, string>(records.Count);
            if (changeLogRecorder is not null)
            {
                var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                var changeLogEntries = new List<LcChangeLog>();

                foreach (var rec in records)
                {
                    var delId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                    var bId = Guid.NewGuid().ToString("N");
                    batchIdByHeaderId[delId] = bId;

                    var typed = ReadTypedHeaderValues(config, rec);
                    var headerChanges = changeLogRecorder.BuildFieldChanges(
                        config.Header?.Fields ?? [], "header", typed, null, "Delete", dictLabelMaps);
                    changeLogEntries.Add(BuildChangeLogEntity(
                        page, tenantId, delId, bId, "header", "单头", null, "删除", "Delete",
                        headerChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                }

                foreach (var detail in config.Details ?? [])
                {
                    if (!deletedDetailsByTable.TryGetValue(detail.Code, out var detailRows))
                        continue;

                    var detailTitle = string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title;
                    var detailFields = detail.Fields ?? [];
                    var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);

                    var rowNoByHeader = new Dictionary<long, int>();
                    foreach (var detailRow in detailRows)
                    {
                        var hId = Convert.ToInt64(detailRow["header_id"], CultureInfo.InvariantCulture);
                        if (!batchIdByHeaderId.TryGetValue(hId, out var bId))
                            continue;

                        var rowNo = rowNoByHeader.GetValueOrDefault(hId, 0) + 1;
                        rowNoByHeader[hId] = rowNo;

                        var dId = Convert.ToInt64(detailRow["id"], CultureInfo.InvariantCulture);
                        var dTyped = ReadTypedDetailRow(detail, dSchema, detailRow);
                        var dChanges = changeLogRecorder.BuildFieldChanges(
                            detailFields, $"details.{detail.Code}", dTyped, null, "Delete", dictLabelMaps, rowNo);
                        changeLogEntries.Add(BuildChangeLogEntity(
                            page, tenantId, hId, bId, detail.Code, detailTitle,
                            dId.ToString(CultureInfo.InvariantCulture), "删除", "Delete",
                            dChanges, userId, currentUser.Account ?? string.Empty, operatorName, now));
                    }
                }

                await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
            }

            foreach (var rec in records)
            {
                var delId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                pendingDiffLogs.Add(new DiffLogEntry
                {
                    TableName = headerSchema.PhysicalTable,
                    PrimaryKey = delId.ToString(CultureInfo.InvariantCulture),
                    DiffType = "Delete",
                    OperatorAccount = currentUser.Account,
                    BeforeJson = JsonSerializer.Serialize(rec, JsonOptions),
                    OperatorId = userId,
                    TenantId = tenantId,
                    CreatedAt = now
                });
            }

            await EnqueuePendingOutboxAsync(sideEffectCtx.PendingOutboxMessages, ct);

            // Step 13：幂等快照
            await SaveIdempotentSnapshotAsync(
                tenantId,
                orgId,
                userId,
                pageCode,
                "delete",
                idempotencyKey,
                bizDedupKey,
                new { ids = ids.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray() },
                now,
                ct);
        }, ct);

        FlushQueuedLogs(false, null, pendingDiffLogs, pendingOpLogs);
        return new PipelineCommandResult { Data = null, Duplicated = false };
    }

    /// <summary>兼容旧路由 <c>POST /api/v1/lc/{code}/status</c>：映射为内置流转处理器后经过命令管线执行。</summary>
    public async Task<PipelineCommandResult> ExecuteStatusAsync(
        string pageCode,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default)
    {
        var ids = (request.Ids ?? []).Where(x => x > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            throw new BizException("请至少选择一条要变更状态的单据", 400, 400);
        }

        if (request.To is not (0 or 1 or 2 or 3))
        {
            throw new BizException($"不支持的目标状态 '{request.To}'", 400, 400);
        }

        var (userId, tenantId, orgId, userContext) = await RequireAuthContextAsync(ct);
        var (page, config) = await LoadPublishedPageAsync(pageCode, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);

        if (!LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource) && request.To is 1 or 2)
        {
            throw new BizException("当前页面未启用审核流程", 400, 400);
        }

        // 先读取目标单据状态以精确判定需要 audit 还是 unaudit 权限（如 2 -> 1 属于 unaudit，3 -> 2 属于 reopen）
        var previewRecords = await LoadRawHeadersByIdsAsync(config, ids, tenantId, userId);
        if (previewRecords.Count > 0)
        {
            var previewFrom = ReadIntColumn(previewRecords[0], "doc_status", 0);
            if (previewFrom == 3 && (request.To == 2 || (request.To == 0 && !LowCodeTableSchemaHelper.IsAuditEnabled(config))))
            {
                await EnsureAnyActionPermissionAsync(userId, tenantId, pageCode, ["audit", "reopen", "other"], ct);
            }
            else
            {
                var previewPerm = (previewFrom, request.To) switch
                {
                    (1, 0) or (2, 1) => "unaudit",
                    (0, 1) or (1, 2) => "audit",
                    _ when request.To == 0 && LowCodeTableSchemaHelper.IsAuditEnabled(config) => "unaudit",
                    _ => "audit"
                };
                await EnsureActionPermissionAsync(userId, tenantId, pageCode, previewPerm, ct);
            }
        }
        else
        {
            var fallbackPerm = request.To == 0 && LowCodeTableSchemaHelper.IsAuditEnabled(config) ? "unaudit" : "audit";
            await EnsureActionPermissionAsync(userId, tenantId, pageCode, fallbackPerm, ct);
        }

        var replay = await TryReplayIdempotentAsync(
            tenantId, userId, pageCode, "status", request.IdempotencyKey, request.BizDedupKey, ct);
        if (replay is not null)
        {
            return replay;
        }

        var pendingDiffLogs = new List<DiffLogEntry>();
        var pendingOpLogs = new List<OpLogEntry>();
        var pendingOutboxMessages = new List<OutboxEnqueueItem>();

        IDisposable? scopeHandle = null;
        if (TransitionRuntimeExecutionScope.Current is null && (!string.IsNullOrWhiteSpace(request.OverrideReason) || request.Depth is > 0))
        {
            scopeHandle = TransitionRuntimeExecutionScope.Push(new TransitionRuntimeExecutionState
            {
                OverrideReason = request.OverrideReason,
                Depth = request.Depth ?? 1
            });
        }

        try
        {
            await ExecuteWithLockAsync(useExistingTransaction: false, async () =>
            {
                await dbLockManager.LockRowsAsync(db, headerSchema.PhysicalTable, ids, ct);
                var records = await LoadRawHeadersByIdsAsync(config, ids, tenantId, userId);
                if (records.Count != ids.Count)
                {
                    throw new BizException("部分待流转单据不存在或无权访问", 404, 404);
                }

                await EnsureNotHeldIfBlockedAsync(pageCode, ids, tenantId, isBlockedWhenHeld: true, ct);

                var firstStatus = ReadIntColumn(records[0], "doc_status", 0);
                foreach (var rec in records)
                {
                    if (ReadIntColumn(rec, "doc_status", 0) != firstStatus)
                    {
                        throw new BizException("批量状态流转要求所选单据当前状态一致", 422, 422);
                    }
                }

                var (handler, actionLabel, stage) = ResolveFlowHandlerFromTransition(firstStatus, request.To, config);
                if (handler is "builtin.flow.unconfirm" or "builtin.flow.unaudit")
                {
                    await EnsureActionPermissionAsync(userId, tenantId, pageCode, "unaudit", ct);
                }

                var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);
                var validator = CreateValidator();

                foreach (var rec in records)
                {
                    var recId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                    var typedHeader = ReadTypedHeaderValues(config, rec);
                    var typedDetails = await LoadTypedDetailsAsync(config, recId, tenantId);
                    var evalCtx = await validator.BuildRuleEvalContextAsync(
                        config, typedHeader, typedDetails, paramSnapshot, tenantId, recId, firstStatus, userContext, ct);
                    await EvaluateStageRulesAndLinksAsync(
                        pageCode, config, evalCtx, stage, trigger: null, request.AcknowledgedWarnings, null, tenantId, userId, pendingOpLogs, ct);
                }

                await ApplyStatusTransitionBatchAsync(
                    page,
                    config,
                    headerSchema,
                    records,
                    ids,
                    fromStatus: firstStatus,
                    toStatus: request.To,
                    handler,
                    actionLabel,
                    commandType: "status",
                    actionConfig: null,
                    opinion: request.Opinion ?? request.Reason,
                    paramSnapshot,
                    tenantId,
                    userId,
                    orgId,
                    pendingDiffLogs,
                    pendingOpLogs,
                    pendingOutboxMessages,
                    ct);

                await EnqueuePendingOutboxAsync(pendingOutboxMessages, ct);

                await SaveIdempotentSnapshotAsync(
                    tenantId,
                    orgId,
                    userId,
                    pageCode,
                    "status",
                    request.IdempotencyKey,
                    request.BizDedupKey,
                    new { ids = ids.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray(), to = request.To },
                    _timeProvider.GetUtcNow().UtcDateTime,
                    ct);
            }, ct);
        }
        finally
        {
            scopeHandle?.Dispose();
        }

        FlushQueuedLogs(false, null, pendingDiffLogs, pendingOpLogs);
        return new PipelineCommandResult { Data = null, Duplicated = false };
    }

    /// <summary>单张单据执行操作（<c>POST /api/v1/lc/{code}/{id}/actions/{actionCode}</c>）。</summary>
    public async Task<PipelineCommandResult> ExecuteSingleActionAsync(
        string pageCode,
        long id,
        string actionCode,
        RuntimeActionExecuteRequest request,
        CancellationToken ct = default)
    {
        var (userId, tenantId, orgId, userContext) = await RequireAuthContextAsync(ct);
        var (page, config) = await LoadPublishedPageAsync(pageCode, ct);

        // §7.7 第 1 步：操作存在且启用
        var actionConfig = ResolveAndValidateActionExists(config, actionCode);

        // §7.7 第 2 步：作用范围与选中数量匹配
        if (actionConfig.Scope is "row" or "detailToolbar" or "batch" && id <= 0)
        {
            throw new BizException($"操作 '{actionConfig.Label}' 必须指定目标单据", 400, 400);
        }

        var commandType = $"action:{actionCode}";
        var replay = await TryReplayIdempotentAsync(
            tenantId, userId, pageCode, commandType, request.IdempotencyKey, request.BizDedupKey, ct);
        if (replay is not null)
        {
            return replay;
        }

        // 先鉴权，确保未授权用户收到 403；同时校验逐单 EnabledWhen
        await EnsureActionPermissionAsync(userId, tenantId, pageCode, actionConfig, ct);

        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        if (id > 0 && actionConfig.EnabledWhen is { } ewEl && ewEl.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            var previewRecord = await LoadRawHeaderRowAsync(config, id, tenantId, userId);
            if (previewRecord is not null)
            {
                var typedH = ReadTypedHeaderValues(config, previewRecord);
                var typedD = await LoadTypedDetailsAsync(config, id, tenantId);
                var evalCtx = await CreateValidator().BuildRuleEvalContextAsync(
                    config, typedH, typedD, null, tenantId, id, ReadIntColumn(previewRecord, "doc_status", 0), userContext, ct);
                if (!EvaluateEnabledWhen(ewEl, evalCtx))
                {
                    throw new BizException(actionConfig.DisabledReason ?? $"当前单据状态不允许执行操作 '{actionConfig.Label}'", 422, 422);
                }
            }
        }

        var pluginAction = ResolveAndValidatePluginWhitelist(pageCode, actionConfig);

        return await RunActionInsidePipelineAsync(
            page,
            config,
            headerSchema,
            actionConfig,
            pluginAction,
            id > 0 ? [id] : [],
            request,
            userId,
            tenantId,
            orgId,
            userContext,
            ct);
    }

    /// <summary>
    /// 批量或自定义操作执行（<c>POST /api/v1/lc/{code}/actions/{actionCode}</c>）：
    /// 按 §7.7 顺序前置校验后，对每张单据在独立事务中通过 13 步命令管线执行并汇总 <c>succeeded</c> / <c>failed</c>。
    /// </summary>
    public async Task<object?> ExecuteBatchActionAsync(
        string pageCode,
        string actionCode,
        RuntimeCustomActionRequest request,
        CancellationToken ct = default)
    {
        var ids = (request.Ids ?? []).Where(x => x > 0).Distinct().ToList();
        var (userId, tenantId, orgId, userContext) = await RequireAuthContextAsync(ct);
        var (page, config) = await LoadPublishedPageAsync(pageCode, ct);

        // §7.7 1. 操作存在且启用
        var actionConfig = ResolveAndValidateActionExists(config, actionCode);

        // §7.7 2. 作用范围与选中数匹配
        ValidateActionScopeCount(actionConfig, ids.Count);

        // §7.7 4-5. 权限校验 & 插件白名单校验
        await EnsureActionPermissionAsync(userId, tenantId, pageCode, actionConfig, ct);
        var pluginAction = ResolveAndValidatePluginWhitelist(pageCode, actionConfig);

        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);

        var singleReq = new RuntimeActionExecuteRequest
        {
            IdempotencyKey = request.IdempotencyKey,
            BizDedupKey = request.BizDedupKey,
            AcknowledgedWarnings = request.AcknowledgedWarnings,
            Opinion = request.Opinion,
            Reason = request.Reason,
            OverrideReason = request.OverrideReason,
            Depth = request.Depth,
            ResultNote = request.ResultNote,
            DetailCode = request.DetailCode,
            LineId = request.LineId,
            Payload = request.Payload
        };

        if (ids.Count == 0)
        {
            var toolbarRes = await RunActionInsidePipelineAsync(
                page, config, headerSchema, actionConfig, pluginAction, [], singleReq, userId, tenantId, orgId, userContext, ct);
            return toolbarRes.Data;
        }

        var batchResult = new BatchActionResult();
        foreach (var id in ids)
        {
            string? docNo = null;
            try
            {
                var rawRec = await LoadRawHeaderRowAsync(config, id, tenantId, userId)
                    ?? throw new BizException("单据记录不存在或无权访问", 404, 404);
                var typedHeader = ReadTypedHeaderValues(config, rawRec);
                docNo = ExtractDocNo(config, typedHeader);

                if (actionConfig.EnabledWhen is { } ewEl && ewEl.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var typedD = await LoadTypedDetailsAsync(config, id, tenantId);
                    var evalCtx = await CreateValidator().BuildRuleEvalContextAsync(
                        config, typedHeader, typedD, null, tenantId, id, ReadIntColumn(rawRec, "doc_status", 0), userContext, ct);
                    if (!EvaluateEnabledWhen(ewEl, evalCtx))
                    {
                        throw new BizException(actionConfig.DisabledReason ?? $"当前单据状态不允许执行操作 '{actionConfig.Label}'", 422, 422);
                    }
                }

                    var itemReq = string.IsNullOrWhiteSpace(request.IdempotencyKey)
                        ? singleReq
                        : new RuntimeActionExecuteRequest
                        {
                            IdempotencyKey = $"{request.IdempotencyKey}:{id}",
                            BizDedupKey = string.IsNullOrWhiteSpace(request.BizDedupKey) ? null : $"{request.BizDedupKey}:{id}",
                            AcknowledgedWarnings = request.AcknowledgedWarnings,
                            Opinion = request.Opinion,
                            Reason = request.Reason,
                            OverrideReason = request.OverrideReason,
                            Depth = request.Depth,
                            ResultNote = request.ResultNote,
                            DetailCode = request.DetailCode,
                            LineId = request.LineId,
                            Payload = request.Payload
                        };

                var res = await RunActionInsidePipelineAsync(
                    page, config, headerSchema, actionConfig, pluginAction, [id], itemReq, userId, tenantId, orgId, userContext, ct);

                batchResult.Succeeded.Add(new BatchActionSucceededItem
                {
                    Id = id,
                    DocNo = res.DocNo ?? docNo
                });
            }
            catch (BizException ex)
            {
                batchResult.Failed.Add(new BatchActionFailedItem
                {
                    Id = id,
                    DocNo = docNo,
                    Reason = ex.Message
                });
            }
            catch (ValidationException ex)
            {
                batchResult.Failed.Add(new BatchActionFailedItem
                {
                    Id = id,
                    DocNo = docNo,
                    Reason = string.Join("；", ex.Errors.Select(e => e.ErrorMessage))
                });
            }
        }

        return batchResult;
    }

    private async Task<PipelineCommandResult> RunActionInsidePipelineAsync(
        LcPage page,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        PageActionConfig actionConfig,
        IPageAction? pluginAction,
        IReadOnlyList<long> ids,
        RuntimeActionExecuteRequest request,
        long userId,
        long tenantId,
        long orgId,
        IReadOnlyDictionary<string, object?> userContext,
        CancellationToken ct)
    {
        var pageCode = page.Code;
        var commandType = $"action:{actionConfig.Code}";
        var replay = await TryReplayIdempotentAsync(
            tenantId, userId, pageCode, commandType, request.IdempotencyKey, request.BizDedupKey, ct);
        if (replay is not null)
        {
            return replay;
        }

        object? actionData = null;
        string? docNo = null;
        var pendingDiffLogs = new List<DiffLogEntry>();
        var pendingOpLogs = new List<OpLogEntry>();
        var pendingOutboxMessages = new List<OutboxEnqueueItem>();

        IDisposable? scopeHandle = null;
        if (TransitionRuntimeExecutionScope.Current is null && (!string.IsNullOrWhiteSpace(request.OverrideReason) || request.Depth is > 0))
        {
            scopeHandle = TransitionRuntimeExecutionScope.Push(new TransitionRuntimeExecutionState
            {
                OverrideReason = request.OverrideReason,
                Depth = request.Depth ?? 1
            });
        }

        try
        {
            await ExecuteWithLockAsync(useExistingTransaction: false, async () =>
            {
                // Step 2：加锁、加载记录与挂起检查
                var records = new List<Dictionary<string, object?>>();
                if (ids.Count > 0)
                {
                    await dbLockManager.LockRowsAsync(db, headerSchema.PhysicalTable, ids, ct);
                    records = await LoadRawHeadersByIdsAsync(config, ids, tenantId, userId);
                    if (records.Count != ids.Count)
                    {
                        throw new BizException("部分待操作单据不存在或无权访问", 404, 404);
                    }

                    docNo = ExtractDocNo(config, ReadTypedHeaderValues(config, records[0]));

                    var blockedWhenHeld = actionConfig.BlockedWhenHeld ??
                        (FlowHandlers.Contains(actionConfig.Handler) || string.Equals(actionConfig.Handler, "builtin.revokeLine", StringComparison.Ordinal));
                    if (string.Equals(actionConfig.Handler, "builtin.hold", StringComparison.Ordinal)
                        || string.Equals(actionConfig.Handler, "builtin.release", StringComparison.Ordinal))
                    {
                        blockedWhenHeld = false;
                    }

                    await EnsureNotHeldIfBlockedAsync(pageCode, ids, tenantId, blockedWhenHeld, ct);
                }

                // Step 3：参数快照
                var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);

                // Step 7：按操作所属 stage 执行 validate 与 requireLinked
                var stage = ResolveStageForAction(actionConfig.Handler);
                var validator = CreateValidator();
                var typedHeaders = new List<Dictionary<string, object?>>(records.Count);
                var typedDetailsList = new List<Dictionary<string, List<Dictionary<string, object?>>>>(records.Count);

                foreach (var rec in records)
                {
                    var recId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                    var th = ReadTypedHeaderValues(config, rec);
                    var td = await LoadTypedDetailsAsync(config, recId, tenantId);
                    typedHeaders.Add(th);
                    typedDetailsList.Add(td);

                    var evalCtx = await validator.BuildRuleEvalContextAsync(
                        config, th, td, paramSnapshot, tenantId, recId, ReadIntColumn(rec, "doc_status", 0), userContext, ct);
                    await EvaluateStageRulesAndLinksAsync(
                        pageCode, config, evalCtx, stage, trigger: null, request.AcknowledgedWarnings, null, tenantId, userId, pendingOpLogs, ct);
                }

                var now = _timeProvider.GetUtcNow().UtcDateTime;
                var handler = actionConfig.Handler;
                var systemWriter = ResolveSystemWriterIfNeeded(config);
                var handledFlowSideEffects = false;

                // Step 8 + 9：分派内置流转、下推、挂起/解挂、撤销明细或系统表操作
                if (FlowHandlers.Contains(handler))
                {
                    var firstStatus = records.Count > 0 ? ReadIntColumn(records[0], "doc_status", 0) : 0;
                    foreach (var rec in records)
                    {
                        if (ReadIntColumn(rec, "doc_status", 0) != firstStatus)
                        {
                            throw new BizException("所选单据当前状态不一致，无法执行同一流转操作", 422, 422);
                        }
                    }

                    var toStatus = ResolveTargetStatusForFlowHandler(handler, firstStatus, config);
                    await ApplyStatusTransitionBatchAsync(
                        page,
                        config,
                        headerSchema,
                        records,
                        ids,
                        firstStatus,
                        toStatus,
                        handler,
                        actionConfig.Label,
                        commandType,
                        actionConfig,
                        opinion: request.Opinion ?? request.Reason,
                        paramSnapshot,
                        tenantId,
                        userId,
                        orgId,
                        pendingDiffLogs,
                        pendingOpLogs,
                        pendingOutboxMessages,
                        ct);
                    handledFlowSideEffects = true;
                    actionData = new { ids = ids.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray(), to = toStatus };
                }
                else if (string.Equals(handler, "convert", StringComparison.Ordinal))
                {
                    if (ids.Count != 1)
                    {
                        throw new BizException("下推操作必须指定单张来源单据", 400, 400);
                    }

                    var transitionExec = serviceProvider?.GetService(typeof(ITransitionExecutionService)) as ITransitionExecutionService
                        ?? throw new BizException("单据流转执行服务未注册", 500, 500);
                    actionData = await transitionExec.ConvertFromActionAsync(pageCode, ids[0], actionConfig, request, ct);
                }
                else if (string.Equals(handler, "builtin.hold", StringComparison.Ordinal))
                {
                    actionData = await ExecuteHoldAsync(pageCode, ids, request.Reason ?? request.Opinion, tenantId, orgId, userId, now, ct);
                }
                else if (string.Equals(handler, "builtin.release", StringComparison.Ordinal))
                {
                    actionData = await ExecuteReleaseHoldAsync(pageCode, ids, request.ResultNote ?? request.Reason ?? request.Opinion, tenantId, userId, now, ct);
                }
                else if (string.Equals(handler, "builtin.revokeLine", StringComparison.Ordinal))
                {
                    actionData = await ExecuteRevokeLineAsync(
                        pageCode, config, records[0], ids[0], request, tenantId, orgId, userId, now, ct);
                }
                else if (systemWriter is not null && pluginAction is null)
                {
                    actionData = await systemWriter.ExecuteActionAsync(new SystemActionContext
                    {
                        PageCode = pageCode,
                        SourceCode = config.Basic.SystemSource!,
                        TenantId = tenantId,
                        UserId = userId,
                        ActionCode = actionConfig.Code,
                        Handler = actionConfig.Handler,
                        ActionConfig = actionConfig,
                        Payload = request.Payload,
                        Config = config,
                        Db = db,
                        Ids = ids,
                        Records = records
                    }, ct);
                }

                // Step 9 补充：statusFields By.Action 推进 & record 汇总
                for (var i = 0; i < records.Count; i++)
                {
                    var recId = Convert.ToInt64(records[i]["id"], CultureInfo.InvariantCulture);
                    await EvaluateStatusFieldActionTransitionsAsync(
                        page, config, headerSchema, recId, actionConfig.Code, handler, tenantId, userId, orgId, typedHeaders[i], pendingOpLogs, ct);

                    if (systemWriter is null && config.Details.Any(d => string.Equals(d.Kind, "record", StringComparison.Ordinal)))
                    {
                        await AggregateRecordSlotsAsync(config, headerSchema, recId, tenantId, userId, now);
                    }
                }

                // Step 10：副作用处理器（流转处理器已在 ApplyStatusTransitionBatchAsync 内按单逐一执行 Step 10）
                if (!handledFlowSideEffects)
                {
                    var firstHeader = typedHeaders.Count > 0 ? typedHeaders[0] : new Dictionary<string, object?>(StringComparer.Ordinal);
                    var firstDetails = typedDetailsList.Count > 0 ? typedDetailsList[0] : new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
                    var sideEffectCtx = new CommandPipelineContext
                    {
                        CommandType = commandType,
                        PageCode = pageCode,
                        TenantId = tenantId,
                        UserId = userId,
                        OrgId = orgId,
                        OperatorAccount = currentUser.Account ?? TransitionRuntimeExecutionScope.Current?.ActorAccount,
                        Page = page,
                        Config = config,
                        Db = db,
                        RecordId = ids.Count > 0 ? ids[0] : 0,
                        Ids = ids,
                        HeaderValues = firstHeader,
                        DetailRows = firstDetails,
                        ActionCode = actionConfig.Code,
                        ActionConfig = actionConfig,
                        Opinion = request.Opinion,
                        Reason = request.Reason ?? request.OverrideReason,
                        DetailCode = request.DetailCode,
                        LineId = request.LineId,
                        Payload = request.Payload,
                        ParamSnapshot = paramSnapshot,
                        ActionResult = actionData
                    };
                    await ExecuteSideEffectsAsync(sideEffectCtx, ct);
                    pendingDiffLogs.AddRange(sideEffectCtx.PendingDiffLogs);
                    pendingOutboxMessages.AddRange(sideEffectCtx.PendingOutboxMessages);
                }

                // Step 11：IPageAction 插件执行
                if (pluginAction is not null)
                {
                    var legacyCfg = new CustomActionConfig
                    {
                        Code = actionConfig.Code,
                        Label = actionConfig.Label,
                        Handler = actionConfig.Handler,
                        Standalone = actionConfig.Standalone,
                        ConfirmText = actionConfig.ConfirmText,
                        VisibleWhen = actionConfig.VisibleWhen
                    };

                    actionData = await pluginAction.ExecuteAsync(new PageActionContext
                    {
                        PageCode = pageCode,
                        TenantId = tenantId,
                        UserId = userId,
                        OperatorAccount = currentUser.Account,
                        Config = config,
                        ActionConfig = legacyCfg,
                        CanonicalActionConfig = actionConfig,
                        Ids = ids,
                        Records = records,
                        Payload = request.Payload,
                        Db = db,
                        AddDiffLog = entry => pendingDiffLogs.Add(entry)
                    }, ct);

                    if (systemWriter is null && config.Details.Any(d => string.Equals(d.Kind, "record", StringComparison.Ordinal)))
                    {
                        foreach (var recId in ids)
                        {
                            await AggregateRecordSlotsAsync(config, headerSchema, recId, tenantId, userId, now);
                        }
                    }

                    // Step 12（自定义插件动作字段变更日志，即使无字段改变也记录流水）
                    if (changeLogRecorder is not null && records.Count > 0)
                    {
                        var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                        var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                        var afterRecords = await LoadRawHeadersByIdsAsync(config, ids, tenantId, userId);
                        var afterById = afterRecords.ToDictionary(
                            r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture));
                        var headerFields = config.Header?.Fields ?? [];
                        var actionChangeLogs = new List<LcChangeLog>(records.Count);

                        for (var i = 0; i < records.Count; i++)
                        {
                            var recId = Convert.ToInt64(records[i]["id"], CultureInfo.InvariantCulture);
                            var afterTyped = afterById.TryGetValue(recId, out var afterRaw)
                                ? ReadTypedHeaderValues(config, afterRaw)
                                : typedHeaders[i];
                            var diffItems = changeLogRecorder.BuildFieldChanges(
                                headerFields, "header", typedHeaders[i], afterTyped, "Action", dictLabelMaps);

                            actionChangeLogs.Add(BuildChangeLogEntity(
                                page, tenantId, recId, Guid.NewGuid().ToString("N"),
                                "header", "单头", null, actionConfig.Label, "Action",
                                diffItems, userId, currentUser.Account ?? string.Empty, operatorName, now));
                        }

                        await changeLogRecorder.RecordEntriesAsync(actionChangeLogs, ct);
                    }
                }

                // Step 12：操作日志与 Outbox
                pendingOpLogs.Add(new OpLogEntry
                {
                    Module = $"低代码/{pageCode}",
                    Action = $"执行操作:{actionConfig.Label}({actionConfig.Code})",
                    OperatorId = userId,
                    OperatorAccount = currentUser.Account ?? TransitionRuntimeExecutionScope.Current?.ActorAccount,
                    TenantId = tenantId,
                    CreatedAt = now
                });

                foreach (var rec in records)
                {
                    var rId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                    pendingDiffLogs.Add(new DiffLogEntry
                    {
                        TableName = headerSchema.PhysicalTable,
                        PrimaryKey = rId.ToString(CultureInfo.InvariantCulture),
                        DiffType = $"Action:{actionConfig.Code}",
                        OperatorAccount = currentUser.Account,
                        BeforeJson = JsonSerializer.Serialize(rec, JsonOptions),
                        AfterJson = JsonSerializer.Serialize(new { action = actionConfig.Code, label = actionConfig.Label }, JsonOptions),
                        OperatorId = userId,
                        TenantId = tenantId,
                        CreatedAt = now
                    });
                }

                await EnqueuePendingOutboxAsync(pendingOutboxMessages, ct);

                // Step 13：幂等快照
                var snapshotObj = actionData ?? new { recordId = ids.Count > 0 ? ids[0].ToString(CultureInfo.InvariantCulture) : null, action = actionConfig.Code };
                await SaveIdempotentSnapshotAsync(
                    tenantId, orgId, userId, pageCode, commandType, request.IdempotencyKey, request.BizDedupKey, snapshotObj, now, ct);
            }, ct);
        }
        finally
        {
            scopeHandle?.Dispose();
        }

        FlushQueuedLogs(false, null, pendingDiffLogs, pendingOpLogs);

        return new PipelineCommandResult
        {
            Data = actionData,
            RecordId = ids.Count > 0 ? ids[0] : null,
            DocNo = docNo,
            Duplicated = false
        };
    }

    // ==================== 内置处理器：状态流转 / 挂起 / 解挂 / 撤销明细 ====================

    private async Task ApplyStatusTransitionBatchAsync(
        LcPage page,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        List<Dictionary<string, object?>> records,
        IReadOnlyList<long> ids,
        int fromStatus,
        int toStatus,
        string handler,
        string actionLabel,
        string commandType,
        PageActionConfig? actionConfig,
        string? opinion,
        IParamSnapshot paramSnapshot,
        long tenantId,
        long userId,
        long orgId,
        List<DiffLogEntry> pendingDiffLogs,
        List<OpLogEntry> pendingOpLogs,
        List<OutboxEnqueueItem> pendingOutboxMessages,
        CancellationToken ct)
    {
        var pageCode = page.Code;
        if (string.Equals(handler, "builtin.flow.reject", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(opinion))
        {
            throw new BizException("驳回单据必须填写驳回意见", 400, 400);
        }

        if (handler is "builtin.flow.close" or "builtin.flow.reopen" && string.IsNullOrWhiteSpace(opinion))
        {
            throw new BizException(handler == "builtin.flow.close" ? "关闭单据必须填写关闭原因" : "重新打开单据必须填写原因", 400, 400);
        }

        if (string.Equals(handler, "builtin.flow.reopen", StringComparison.Ordinal))
        {
            foreach (var rec in records)
            {
                if (ReadIntColumn(rec, "progress", 0) == 2)
                {
                    throw new BizException("单据下游已执行完毕，无需重开", 422, 422);
                }
            }
        }

        if (handler is "builtin.flow.unconfirm" or "builtin.flow.unaudit" or "builtin.flow.reject")
        {
            var actionText = handler switch
            {
                "builtin.flow.unconfirm" => "取消确认",
                "builtin.flow.unaudit" => "反审核",
                "builtin.flow.reject" => "驳回",
                _ => "退回"
            };
            await EnsureNoActiveDownstreamLinksAsync(pageCode, ids, tenantId, actionText, ct);
        }

        if (toStatus == (int)DocStatus.Audited && fromStatus < (int)DocStatus.Audited)
        {
            foreach (var rec in records)
            {
                var creatorId = ReadNullableLongColumn(rec, "created_by");
                if (creatorId is > 0
                    && creatorId.Value == userId
                    && await IsForbidSelfAuditEnabledAsync(paramSnapshot, rec, ct))
                {
                    throw new BizException("已启用禁止自审，制单人不能审核自己创建的单据", 422, 422);
                }
            }
        }

        // Step 8：BeforeStatusAsync / OnStatusChangingAsync
        var pageHandlers = extensibilityRegistry.GetHandlers(pageCode);
        var statusCtx = new PageStatusChangeContext
        {
            PageCode = pageCode,
            Ids = ids,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            ActionCode = handler,
            Opinion = opinion,
            Records = records,
            TenantId = tenantId,
            UserId = userId,
            Config = config,
            Db = db
        };

        var systemWriter = ResolveSystemWriterIfNeeded(config);
        if (systemWriter is null && pageHandlers.Count > 0)
        {
            foreach (var ph in pageHandlers)
            {
                await ph.OnStatusChangingAsync(statusCtx, ct);
                await ph.BeforeStatusAsync(statusCtx, (DocStatus)fromStatus, (DocStatus)toStatus, ct);
            }
        }

        // Step 9：更新数据库状态 & 写入 lc_opinion
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (systemWriter is not null)
        {
            var sysAction = handler switch
            {
                "builtin.flow.confirm" => "confirm",
                "builtin.flow.unconfirm" => "unconfirm",
                "builtin.flow.audit" => "audit",
                "builtin.flow.unaudit" => "unaudit",
                "builtin.flow.reject" => "reject",
                "builtin.flow.close" => "close",
                "builtin.flow.reopen" => "reopen",
                _ => "status"
            };
            await systemWriter.ChangeStatusAsync(new SystemStatusContext
            {
                PageCode = pageCode,
                SourceCode = config.Basic.SystemSource!,
                TenantId = tenantId,
                UserId = userId,
                Action = sysAction,
                Opinion = opinion,
                Config = config,
                Db = db,
                Ids = ids,
                Records = records
            }, ct);
        }
        else
        {
            var hdrTable = QuoteIdent(headerSchema.PhysicalTable);
            var pars = new List<SugarParameter>
            {
                new("@toStatus", toStatus),
                new("@userId", userId),
                new("@now", now),
                new("@tenantId", tenantId)
            };
            var inNames = BuildIdParams(ids, pars);

            var setExpr = handler switch
            {
                "builtin.flow.confirm" =>
                    "\"doc_status\" = @toStatus, \"confirmed_by\" = @userId, \"confirmed_at\" = @now, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1",
                "builtin.flow.unconfirm" or "builtin.flow.reject" =>
                    "\"doc_status\" = @toStatus, \"confirmed_by\" = NULL, \"confirmed_at\" = NULL, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1",
                "builtin.flow.audit" =>
                    "\"doc_status\" = @toStatus, \"audited_by\" = @userId, \"audited_at\" = @now, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1",
                "builtin.flow.unaudit" =>
                    "\"doc_status\" = @toStatus, \"audited_by\" = NULL, \"audited_at\" = NULL, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1",
                "builtin.flow.close" =>
                    "\"doc_status\" = @toStatus, \"closed_by\" = @userId, \"closed_at\" = @now, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1",
                "builtin.flow.reopen" =>
                    "\"doc_status\" = @toStatus, \"closed_by\" = NULL, \"closed_at\" = NULL, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1",
                _ =>
                    "\"doc_status\" = @toStatus, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1"
            };

            await db.Ado.ExecuteCommandAsync(
                $"UPDATE {hdrTable} SET {setExpr} WHERE \"id\" IN ({string.Join(", ", inNames)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                pars.ToArray());
        }

        if (handler is "builtin.flow.reject" or "builtin.flow.close" or "builtin.flow.reopen")
        {
            var opinionAction = handler switch
            {
                "builtin.flow.reject" => "Reject",
                "builtin.flow.close" => "Close",
                "builtin.flow.reopen" => "Reopen",
                _ => "Note"
            };

            var opinions = ids.Select(rid => new LcOpinion
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageCode = pageCode,
                RecordId = rid,
                Action = opinionAction,
                Opinion = opinion!.Trim(),
                OperatorId = userId,
                At = now
            }).ToList();
            await db.Insertable(opinions).ExecuteCommandAsync(ct);
        }

        // Step 10：流转副作用处理器（重开动作恢复已审核状态继续执行余量，不触发逆向冲回与下游引用拦截）
        if (!string.Equals(handler, "builtin.flow.reopen", StringComparison.Ordinal))
        {
            var resolvedActionConfig = actionConfig ?? new PageActionConfig
            {
                Code = handler,
                Label = actionLabel,
                Handler = handler
            };
            foreach (var rec in records)
            {
                var recId = Convert.ToInt64(rec["id"], CultureInfo.InvariantCulture);
                var typedH = ReadTypedHeaderValues(config, rec);
                var typedD = await LoadTypedDetailsAsync(config, recId, tenantId);
                var sideEffectCtx = new CommandPipelineContext
                {
                    CommandType = commandType,
                    PageCode = pageCode,
                    TenantId = tenantId,
                    UserId = userId,
                    OrgId = orgId,
                    OperatorAccount = currentUser.Account ?? TransitionRuntimeExecutionScope.Current?.ActorAccount,
                    Page = page,
                    Config = config,
                    Db = db,
                    RecordId = recId,
                    Ids = [recId],
                    HeaderValues = typedH,
                    BeforeHeaderRow = rec,
                    DetailRows = typedD,
                    ActionCode = resolvedActionConfig.Code,
                    ActionConfig = resolvedActionConfig,
                    FromStatus = (DocStatus)fromStatus,
                    ToStatus = (DocStatus)toStatus,
                    Opinion = opinion,
                    Reason = opinion,
                    ParamSnapshot = paramSnapshot
                };
                await ExecuteSideEffectsAsync(sideEffectCtx, ct);
                pendingDiffLogs.AddRange(sideEffectCtx.PendingDiffLogs);
                pendingOutboxMessages.AddRange(sideEffectCtx.PendingOutboxMessages);
            }
        }

        // Step 11：AfterStatusAsync
        if (systemWriter is null && pageHandlers.Count > 0)
        {
            foreach (var ph in pageHandlers)
            {
                await ph.AfterStatusAsync(statusCtx, (DocStatus)fromStatus, (DocStatus)toStatus, ct);
            }
        }

        // Step 12：写入状态异动日志
        if (changeLogRecorder is not null)
        {
            var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
            var statusItem = changeLogRecorder.BuildStatusChangeItem(fromStatus, toStatus);
            var changeLogEntries = new List<LcChangeLog>(ids.Count);
            foreach (var rid in ids)
            {
                changeLogEntries.Add(BuildChangeLogEntity(
                    page, tenantId, rid, Guid.NewGuid().ToString("N"), "header", "单头", null, actionLabel, "Status",
                    [statusItem], userId, currentUser.Account ?? string.Empty, operatorName, now));
            }
            await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
        }

        foreach (var rid in ids)
        {
            pendingDiffLogs.Add(new DiffLogEntry
            {
                TableName = headerSchema.PhysicalTable,
                PrimaryKey = rid.ToString(CultureInfo.InvariantCulture),
                    DiffType = "StatusChange",
                    OperatorAccount = currentUser.Account,
                BeforeJson = JsonSerializer.Serialize(new { docStatus = fromStatus }, JsonOptions),
                AfterJson = JsonSerializer.Serialize(new { docStatus = toStatus, action = handler, opinion }, JsonOptions),
                OperatorId = userId,
                TenantId = tenantId,
                CreatedAt = now
            });
        }

        pendingOpLogs.Add(new OpLogEntry
        {
            Module = $"低代码/{pageCode}",
            Action = $"单据流转:{actionLabel}({fromStatus}->{toStatus})",
            OperatorId = userId,
            OperatorAccount = currentUser.Account,
            TenantId = tenantId,
            CreatedAt = now
        });
    }

    private async Task<object> ExecuteHoldAsync(
        string pageCode,
        IReadOnlyList<long> ids,
        string? reason,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (ids.Count == 0)
            throw new BizException("请指定要挂起的单据记录", 400, 400);
        if (string.IsNullOrWhiteSpace(reason))
            throw new BizException("挂起操作必须填写挂起原因", 400, 400);

        var activeHolds = await db.Queryable<LcHold>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.PageCode == pageCode && ids.Contains(h.RecordId) && h.IsActive)
            .ToListAsync(ct);

        if (activeHolds.Count > 0)
        {
            throw new BizException($"记录已处于挂起状态：{activeHolds[0].Reason}", 422, 422);
        }

        var trimmedReason = reason.Trim();
        var holds = ids.Select(rid => new LcHold
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageCode = pageCode,
            RecordId = rid,
            Reason = trimmedReason,
            HeldBy = userId,
            HeldAt = now,
            IsActive = true
        }).ToList();

        await db.Insertable(holds).ExecuteCommandAsync(ct);
        return new { isHeld = true, reason = trimmedReason };
    }

    private async Task<object> ExecuteReleaseHoldAsync(
        string pageCode,
        IReadOnlyList<long> ids,
        string? resultNote,
        long tenantId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (ids.Count == 0)
            throw new BizException("请指定要解除挂起的单据记录", 400, 400);
        if (string.IsNullOrWhiteSpace(resultNote))
            throw new BizException("解除挂起必须填写处理结果说明", 400, 400);

        var activeHolds = await db.Queryable<LcHold>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.PageCode == pageCode && ids.Contains(h.RecordId) && h.IsActive)
            .ToListAsync(ct);

        if (activeHolds.Count == 0)
        {
            throw new BizException("当前记录未处于挂起状态，无需解除挂起", 422, 422);
        }

        var trimmedNote = resultNote.Trim();
        var holdIds = activeHolds.Select(h => h.Id).ToList();
        await db.Updateable<LcHold>()
            .SetColumns(h => h.IsActive == false)
            .SetColumns(h => h.ReleasedBy == userId)
            .SetColumns(h => h.ReleasedAt == now)
            .SetColumns(h => h.ResultNote == trimmedNote)
            .Where(h => holdIds.Contains(h.Id))
            .ExecuteCommandAsync(ct);

        return new { isHeld = false, resultNote = trimmedNote };
    }

    private async Task<object> ExecuteRevokeLineAsync(
        string pageCode,
        PageConfig config,
        Dictionary<string, object?> rawHeader,
        long recordId,
        RuntimeActionExecuteRequest request,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (LowCodeTableSchemaHelper.IsAuditEnabled(config) && ReadIntColumn(rawHeader, "doc_status", 0) != 2)
        {
            throw new BizException("仅已审核单据允许执行撤销明细操作", 422, 422);
        }

        var reason = request.Reason ?? request.Opinion;
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BizException("撤销明细必须填写撤销原因", 400, 400);
        }

        var detailCode = request.DetailCode?.Trim();
        if (string.IsNullOrWhiteSpace(detailCode) && request.Payload is not null
            && request.Payload.TryGetValue("detailCode", out var dcEl) && dcEl.ValueKind == JsonValueKind.String)
        {
            detailCode = dcEl.GetString()?.Trim();
        }

        var lineId = request.LineId ?? 0;
        if (lineId <= 0 && request.Payload is not null && request.Payload.TryGetValue("lineId", out var lidEl))
        {
            if (lidEl.ValueKind == JsonValueKind.Number && lidEl.TryGetInt64(out var lNum))
                lineId = lNum;
            else if (lidEl.ValueKind == JsonValueKind.String && long.TryParse(lidEl.GetString(), out var lStr))
                lineId = lStr;
        }

        var detailConfig = (config.Details ?? []).FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.Ordinal))
            ?? (config.Details?.Count == 1 ? config.Details[0] : null);
        if (detailConfig is null || lineId <= 0)
        {
            throw new BizException("撤销明细必须指定有效的明细表编码与明细行 ID", 400, 400);
        }

        var alreadyRevoked = await db.Queryable<LcRevokeLog>()
            .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.PageCode == pageCode
                        && r.RecordId == recordId && r.DetailCode == detailConfig.Code && r.LineId == lineId, ct);
        if (alreadyRevoked)
        {
            throw new BizException("该明细行已被撤销，不可重复撤销", 422, 422);
        }

        var detailSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detailConfig.Code, config, systemSourceRegistry);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var detailTable = QuoteIdent(detailSchema.PhysicalTable);
        var rawLineDt = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {detailTable} WHERE \"id\" = @lineId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@lineId", lineId),
                new SugarParameter("@headerId", recordId),
                new SugarParameter("@tenantId", tenantId)
            });

        if (rawLineDt.Rows.Count == 0)
        {
            throw new BizException("目标明细行不存在或不属于当前单据", 404, 404);
        }

        var rawLine = DataRowToDictionary(rawLineDt.Rows[0]);
        var reversalDetails = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (string.Equals(detailConfig.Kind, "record", StringComparison.Ordinal))
        {
            var qtyFields = (detailConfig.Fields ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f.Slot) || f.DataType is "int" or "decimal")
                .Where(f => !string.Equals(f.Code, "line_id", StringComparison.Ordinal)
                         && !string.Equals(f.Code, "source_line_id", StringComparison.Ordinal)
                         && !string.Equals(f.Code, "detail_id", StringComparison.Ordinal))
                .ToList();

            var anyPositiveQty = false;
            var maxSort = await db.Ado.GetIntAsync(
                $"SELECT COALESCE(MAX(\"sort\"), 0) FROM {detailTable} WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                new[] { new SugarParameter("@headerId", recordId), new SugarParameter("@tenantId", tenantId) });

            var reversalRow = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var f in detailConfig.Fields ?? [])
            {
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
                rawLine.TryGetValue(physCol, out var cell);
                var val = ReadFieldCell(cell, f);
                if (qtyFields.Any(qf => qf.Code == f.Code) && val is not null)
                {
                    if (val is int iv)
                    {
                        if (iv < 0)
                            throw new BizException("反向冲回记录本身不可再次撤销", 422, 422);
                        if (iv > 0)
                            anyPositiveQty = true;
                        reversalRow[f.Code] = -iv;
                        reversalDetails[f.Code] = new { from = iv, reversal = -iv };
                    }
                    else if (val is decimal dv)
                    {
                        if (dv < 0m)
                            throw new BizException("反向冲回记录本身不可再次撤销", 422, 422);
                        if (dv > 0m)
                            anyPositiveQty = true;
                        reversalRow[f.Code] = -dv;
                        reversalDetails[f.Code] = new { from = dv, reversal = -dv };
                    }
                    else
                    {
                        reversalRow[f.Code] = val;
                    }
                }
                else
                {
                    reversalRow[f.Code] = val;
                }
            }

            if (!anyPositiveQty)
            {
                throw new BizException("该执行记录行可撤销数量为 0，不可撤销", 422, 422);
            }

            var reversalId = SnowFlakeSingle.Instance.NextId();
            var cols = new List<string>
            {
                "\"id\"", "\"tenant_id\"", "\"org_id\"", "\"created_by\"", "\"created_at\"",
                "\"updated_by\"", "\"updated_at\"", "\"is_deleted\"", "\"header_id\"", "\"sort\"", "\"version\"", "\"progress\""
            };
            var parNames = new List<string>
            {
                "@id", "@tenant_id", "@org_id", "@created_by", "@created_at",
                "@updated_by", "@updated_at", "@is_deleted", "@header_id", "@sort", "@version", "@progress"
            };
            var pars = new List<SugarParameter>
            {
                new("@id", reversalId),
                new("@tenant_id", tenantId),
                new("@org_id", orgId),
                new("@created_by", userId),
                new("@created_at", now),
                new("@updated_by", userId),
                new("@updated_at", now),
                new("@is_deleted", false),
                new("@header_id", recordId),
                new("@sort", maxSort + 1),
                new("@version", 1),
                new("@progress", 0)
            };

            var idx = 0;
            foreach (var f in detailConfig.Fields ?? [])
            {
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
                cols.Add(QuoteIdent(physCol));
                var pName = $"@rf_{idx++}";
                parNames.Add(pName);
                pars.Add(new SugarParameter(pName, reversalRow.GetValueOrDefault(f.Code)));
            }

            await db.Ado.ExecuteCommandAsync(
                $"INSERT INTO {detailTable} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", parNames)})",
                pars.ToArray());

            await AggregateRecordSlotsAsync(config, headerSchema, recordId, tenantId, userId, now);
        }
        else
        {
            var targetFields = (detailConfig.Fields ?? [])
                .Where(f => f.Slot is "done" or "ok" or "ng" or "scrap" or "returned"
                         || string.Equals(f.Code, "executed_qty", StringComparison.Ordinal)
                         || string.Equals(f.Code, "done_qty", StringComparison.Ordinal))
                .ToList();

            if (targetFields.Count == 0)
            {
                throw new BizException("当前明细表未配置可执行撤销的数量槽位字段", 422, 422);
            }

            var setClauses = new List<string>
            {
                "\"updated_by\" = @updatedBy",
                "\"updated_at\" = @updatedAt",
                "\"version\" = \"version\" + 1"
            };
            var pars = new List<SugarParameter>
            {
                new("@updatedBy", userId),
                new("@updatedAt", now),
                new("@lineId", lineId),
                new("@headerId", recordId),
                new("@tenantId", tenantId)
            };

            var anyExecuted = false;
            foreach (var tf in targetFields)
            {
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(tf.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
                rawLine.TryGetValue(physCol, out var cell);
                var val = ReadFieldCell(cell, tf);
                var numVal = val switch
                {
                    int i => (decimal)i,
                    decimal d => d,
                    _ => 0m
                };

                if (numVal < 0m)
                    throw new BizException($"{tf.Label}为负数，无法执行撤销", 422, 422);

                if (numVal > 0m)
                {
                    anyExecuted = true;
                    reversalDetails[tf.Code] = new { from = numVal, to = 0m };
                    var pName = $"@z_{setClauses.Count}";
                    pars.Add(new SugarParameter(pName, tf.DataType == "int" ? (object)0 : 0m));
                    setClauses.Add($"{QuoteIdent(physCol)} = {pName}");
                }
            }

            if (!anyExecuted)
            {
                throw new BizException("该明细行尚未执行或已撤销完成，当前可撤销数量为 0", 422, 422);
            }

            await db.Ado.ExecuteCommandAsync(
                $"UPDATE {detailTable} SET {string.Join(", ", setClauses)} WHERE \"id\" = @lineId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                pars.ToArray());

            await db.Updateable<LcDocLink>()
                .SetColumns(l => l.IsActive == false)
                .Where(l => l.TenantId == tenantId && l.IsActive
                         && ((l.ToPage == pageCode && l.ToId == recordId && l.ToLineId == lineId)
                             || (l.FromPage == pageCode && l.FromId == recordId && l.FromLineId == lineId)))
                .ExecuteCommandAsync(ct);
        }

        var revokeLog = new LcRevokeLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageCode = pageCode,
            RecordId = recordId,
            DetailCode = detailConfig.Code,
            LineId = lineId,
            Reason = reason.Trim(),
            ReversalJson = JsonSerializer.Serialize(reversalDetails, JsonOptions),
            OperatorId = userId,
            At = now
        };
        await db.Insertable(revokeLog).ExecuteCommandAsync(ct);

        return new { detailCode = detailConfig.Code, lineId = lineId.ToString(CultureInfo.InvariantCulture), revoked = true };
    }

    // ==================== 自定义业务状态 & record 执行记录表汇总 ====================

    private async Task EvaluateStatusFieldWhenTransitionsAsync(
        LcPage page,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        long recordId,
        long tenantId,
        long userId,
        long orgId,
        IDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> detailRows,
        IParamSnapshot paramSnapshot,
        IReadOnlyDictionary<string, object?> userContext,
        List<OpLogEntry> pendingOpLogs,
        CancellationToken ct)
    {
        if (config.StatusFields is not { Count: > 0 } statusFields)
            return;

        var evalCtx = await CreateValidator().BuildRuleEvalContextAsync(
            config, new Dictionary<string, object?>(headerValues, StringComparer.Ordinal), detailRows, paramSnapshot, tenantId, recordId, 0, userContext, ct);
        var rootNode = BuildRuleEvalJsonNode(evalCtx);

        foreach (var sf in statusFields)
        {
            var cur = headerValues.TryGetValue(sf.Code, out var curObj) ? Convert.ToString(curObj, CultureInfo.InvariantCulture) : null;
            if (string.IsNullOrEmpty(cur))
                cur = sf.Initial;

            foreach (var tr in sf.Transitions ?? [])
            {
                if (tr.By?.When is not { } whenEl || whenEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    continue;

                if (tr.From.Count > 0 && !tr.From.Contains(cur, StringComparer.Ordinal))
                    continue;

                if (!ruleEngine.EvaluateCondition(whenEl, rootNode))
                    continue;

                await PersistStatusFieldTransitionAsync(
                    page, headerSchema, recordId, sf, cur, tr.To, "条件自动切换", tenantId, userId, orgId, pendingOpLogs, ct);
                headerValues[sf.Code] = tr.To;
                break;
            }
        }
    }

    private async Task EvaluateStatusFieldActionTransitionsAsync(
        LcPage page,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        long recordId,
        string actionCode,
        string handler,
        long tenantId,
        long userId,
        long orgId,
        IDictionary<string, object?> typedHeaderValues,
        List<OpLogEntry> pendingOpLogs,
        CancellationToken ct)
    {
        if (config.StatusFields is not { Count: > 0 } statusFields)
            return;

        foreach (var sf in statusFields)
        {
            var cur = typedHeaderValues.TryGetValue(sf.Code, out var curObj) ? Convert.ToString(curObj, CultureInfo.InvariantCulture) : null;
            if (string.IsNullOrEmpty(cur))
                cur = sf.Initial;

            foreach (var tr in sf.Transitions ?? [])
            {
                var byAction = tr.By?.Action;
                if (string.IsNullOrWhiteSpace(byAction))
                    continue;

                if (!string.Equals(byAction, actionCode, StringComparison.Ordinal)
                    && !string.Equals(byAction, handler, StringComparison.Ordinal))
                    continue;

                if (tr.From.Count > 0 && !tr.From.Contains(cur, StringComparer.Ordinal))
                    continue;

                await PersistStatusFieldTransitionAsync(
                    page, headerSchema, recordId, sf, cur, tr.To, $"操作:{actionCode}", tenantId, userId, orgId, pendingOpLogs, ct);
                typedHeaderValues[sf.Code] = tr.To;
                break;
            }
        }
    }

    private async Task PersistStatusFieldTransitionAsync(
        LcPage page,
        ResolvedHeaderSchema headerSchema,
        long recordId,
        StatusFieldConfig sf,
        string fromVal,
        string toVal,
        string triggerDesc,
        long tenantId,
        long userId,
        long orgId,
        List<OpLogEntry> pendingOpLogs,
        CancellationToken ct)
    {
        if (string.Equals(fromVal, toVal, StringComparison.Ordinal))
            return;

        var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
        var tbl = QuoteIdent(headerSchema.PhysicalTable);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await db.Ado.ExecuteCommandAsync(
            $"UPDATE {tbl} SET {QuoteIdent(physCol)} = @toVal, \"updated_by\" = @userId, \"updated_at\" = @now, \"version\" = \"version\" + 1 " +
            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@toVal", toVal),
                new SugarParameter("@userId", userId),
                new SugarParameter("@now", now),
                new SugarParameter("@id", recordId),
                new SugarParameter("@tenantId", tenantId)
            });

        var fromLbl = sf.Values.FirstOrDefault(v => v.Code == fromVal)?.Label ?? fromVal;
        var toLbl = sf.Values.FirstOrDefault(v => v.Code == toVal)?.Label ?? toVal;

        pendingOpLogs.Add(new OpLogEntry
        {
            Module = $"低代码/{page.Code}",
            Action = $"业务状态变更:{sf.Label}[{fromLbl}->{toLbl}]({triggerDesc})",
            OperatorId = userId,
            OperatorAccount = currentUser.Account,
            TenantId = tenantId,
            CreatedAt = now
        });

        if (changeLogRecorder is not null)
        {
            var opName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
            var item = new FieldChangeItem
            {
                FieldCode = sf.Code,
                FieldLabel = sf.Label,
                FieldPath = $"header.{sf.Code}",
                OldValue = fromVal,
                NewValue = toVal,
                OldDisplay = fromLbl,
                NewDisplay = toLbl
            };
            await changeLogRecorder.RecordEntriesAsync([
                BuildChangeLogEntity(
                    page, tenantId, recordId, Guid.NewGuid().ToString("N"), "header", "单头", null,
                    $"状态:{sf.Label}", "Status", [item], userId, currentUser.Account ?? string.Empty, opName, now)
            ], ct);
        }
    }

    private async Task AggregateRecordSlotsAsync(
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        long recordId,
        long tenantId,
        long userId,
        DateTime now)
    {
        var recordDetails = (config.Details ?? []).Where(d => string.Equals(d.Kind, "record", StringComparison.Ordinal)).ToList();
        if (recordDetails.Count == 0)
            return;

        var editDetails = (config.Details ?? []).Where(d => !string.Equals(d.Kind, "record", StringComparison.Ordinal)).ToList();

        foreach (var recDetail in recordDetails)
        {
            var slotFields = (recDetail.Fields ?? []).Where(f => !string.IsNullOrWhiteSpace(f.Slot)).ToList();
            if (slotFields.Count == 0)
                continue;

            var recSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, recDetail.Code, config, systemSourceRegistry);
            var recRows = await LoadRawDetailRowsAsync(config, recDetail.Code, recordId, tenantId);
            var lineLinkField = (recDetail.Fields ?? []).FirstOrDefault(f =>
                f.Code is "line_id" or "detail_id" or "source_line_id" or "target_line_id");

            foreach (var rf in slotFields)
            {
                var slot = rf.Slot!;
                var recPhysCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(rf.Code, recSchema.IsSystemStorage, recSchema.SystemFieldCodes);

                var headerTarget = (config.Header?.Fields ?? []).FirstOrDefault(f => string.Equals(f.Slot, slot, StringComparison.Ordinal));
                if (headerTarget is not null)
                {
                    decimal total = 0m;
                    foreach (var row in recRows)
                    {
                        row.TryGetValue(recPhysCol, out var cell);
                        total += ReadDecimalOrZero(cell);
                    }

                    if (total < 0m)
                        throw new BizException($"{headerTarget.Label}汇总结果不能为负数", 422, 422);

                    var hdrCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(headerTarget.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
                    var hdrTable = QuoteIdent(headerSchema.PhysicalTable);
                    object persistVal = headerTarget.DataType == "int"
                        ? (int)Math.Round(total, 0, MidpointRounding.AwayFromZero)
                        : Math.Round(total, headerTarget.Scale ?? 2, MidpointRounding.AwayFromZero);

                    await db.Ado.ExecuteCommandAsync(
                        $"UPDATE {hdrTable} SET {QuoteIdent(hdrCol)} = @val, \"updated_by\" = @userId, \"updated_at\" = @now " +
                        "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                        new[]
                        {
                            new SugarParameter("@val", persistVal),
                            new SugarParameter("@userId", userId),
                            new SugarParameter("@now", now),
                            new SugarParameter("@id", recordId),
                            new SugarParameter("@tenantId", tenantId)
                        });
                }

                if (lineLinkField is not null)
                {
                    var linkCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(lineLinkField.Code, recSchema.IsSystemStorage, recSchema.SystemFieldCodes);
                    var sumsByLineId = new Dictionary<long, decimal>();
                    foreach (var row in recRows)
                    {
                        if (!row.TryGetValue(linkCol, out var lidObj) || lidObj is null or DBNull)
                            continue;
                        if (!long.TryParse(Convert.ToString(lidObj, CultureInfo.InvariantCulture), out var targetLid) || targetLid <= 0)
                            continue;

                        row.TryGetValue(recPhysCol, out var cell);
                        sumsByLineId[targetLid] = sumsByLineId.GetValueOrDefault(targetLid) + ReadDecimalOrZero(cell);
                    }

                    foreach (var ed in editDetails)
                    {
                        var detailTarget = (ed.Fields ?? []).FirstOrDefault(f => string.Equals(f.Slot, slot, StringComparison.Ordinal));
                        if (detailTarget is null)
                            continue;

                        var edSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, ed.Code, config, systemSourceRegistry);
                        var edTable = QuoteIdent(edSchema.PhysicalTable);
                        var edCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(detailTarget.Code, edSchema.IsSystemStorage, edSchema.SystemFieldCodes);
                        var edRows = await LoadRawDetailRowsAsync(config, ed.Code, recordId, tenantId);

                        foreach (var er in edRows)
                        {
                            var erId = Convert.ToInt64(er["id"], CultureInfo.InvariantCulture);
                            var lineSum = sumsByLineId.GetValueOrDefault(erId, 0m);
                            if (lineSum < 0m)
                                throw new BizException($"{detailTarget.Label}汇总结果不能为负数", 422, 422);

                            object persistVal = detailTarget.DataType == "int"
                                ? (int)Math.Round(lineSum, 0, MidpointRounding.AwayFromZero)
                                : Math.Round(lineSum, detailTarget.Scale ?? 2, MidpointRounding.AwayFromZero);

                            await db.Ado.ExecuteCommandAsync(
                                $"UPDATE {edTable} SET {QuoteIdent(edCol)} = @val, \"updated_by\" = @userId, \"updated_at\" = @now " +
                                "WHERE \"id\" = @lineId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                                new[]
                                {
                                    new SugarParameter("@val", persistVal),
                                    new SugarParameter("@userId", userId),
                                    new SugarParameter("@now", now),
                                    new SugarParameter("@lineId", erId),
                                    new SugarParameter("@headerId", recordId),
                                    new SugarParameter("@tenantId", tenantId)
                                });
                        }
                    }
                }
            }
        }
    }

    // ==================== 规则校验、关联单据与幂等辅助 ====================

    private async Task EvaluateStageRulesAndLinksAsync(
        string pageCode,
        PageConfig config,
        RuleEvalContext evalCtx,
        string stage,
        string? trigger,
        IReadOnlyList<string>? acknowledgedWarnings,
        SourceLinkInput? sourceLink,
        long tenantId,
        long userId,
        List<OpLogEntry> pendingOpLogs,
        CancellationToken ct)
    {
        var issues = ruleEngine.EvaluateValidateIssues(config, evalCtx, stage, trigger);
        var ackSet = acknowledgedWarnings is { Count: > 0 }
            ? new HashSet<string>(acknowledgedWarnings, StringComparer.Ordinal)
            : [];

        var fieldFailures = new List<ValidationFailure>();
        var unackedWarnings = new List<object>();
        string? firstWarnMessage = null;

        foreach (var issue in issues)
        {
            if (string.Equals(issue.Level, "warn", StringComparison.Ordinal))
            {
                if (ackSet.Contains(issue.RuleId))
                {
                    pendingOpLogs.Add(new OpLogEntry
                    {
                        Module = $"低代码/{pageCode}",
                        Action = $"确认提示规则放行:{issue.RuleId}({issue.Message})",
                        OperatorId = userId,
                        OperatorAccount = currentUser.Account,
                        TenantId = tenantId,
                        CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
                    });
                }
                else
                {
                    firstWarnMessage ??= issue.Message;
                    unackedWarnings.Add(new
                    {
                        ruleId = issue.RuleId,
                        message = issue.Message,
                        field = !string.IsNullOrWhiteSpace(issue.Field) ? issue.Field : issue.Target,
                        detailCode = issue.DetailCode,
                        rowIndex = issue.RowIndex
                    });
                }
                continue;
            }

            var targetField = !string.IsNullOrWhiteSpace(issue.Field) ? issue.Field : issue.Target;
            if (string.IsNullOrWhiteSpace(targetField))
            {
                throw new BizException(issue.Message, 422, 422);
            }

            var errPath = issue.ScopeKind == "detail" && issue.DetailCode is not null && issue.RowIndex.HasValue
                ? $"details.{issue.DetailCode}[{issue.RowIndex.Value}].{targetField}"
                : $"head.{targetField}";

            fieldFailures.Add(new ValidationFailure(errPath, issue.Message)
            {
                ErrorCode = "RULE_VALIDATION_FAILED"
            });
        }

        if (fieldFailures.Count > 0)
        {
            throw new ValidationException(fieldFailures);
        }

        var linkedIssues = await ruleEngine.EvaluateRequireLinkedIssuesAsync(
            config,
            evalCtx,
            stage,
            (req, token) => CheckHasValidLinkedDocumentAsync(req, sourceLink, tenantId, token),
            ct);

        if (linkedIssues.Count > 0)
        {
            throw new BizException(linkedIssues[0].Message, 422, 422);
        }

        if (unackedWarnings.Count > 0)
        {
            throw new BizException(
                firstWarnMessage ?? "存在需要确认的风险提示规则",
                422,
                422,
                new { requireWarningAck = true, warnings = unackedWarnings });
        }
    }

    private async Task<bool> CheckHasValidLinkedDocumentAsync(
        RuleLinkedCheckRequest req,
        SourceLinkInput? createSourceLink,
        long tenantId,
        CancellationToken ct)
    {
        var minStatus = string.Equals(req.Linked.Status, "audited", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        var direction = string.Equals(req.Linked.Direction, "down", StringComparison.OrdinalIgnoreCase) ? "down" : "up";
        var targetPageCode = req.Linked.Page;

        if (string.IsNullOrWhiteSpace(targetPageCode))
            return false;

        List<long> linkedIds;
        if (req.RecordId <= 0)
        {
            if (direction == "up" && createSourceLink is { FromId: > 0 }
                && string.Equals(createSourceLink.FromPage, targetPageCode, StringComparison.Ordinal))
            {
                linkedIds = [createSourceLink.FromId];
            }
            else
            {
                return false;
            }
        }
        else if (direction == "up")
        {
            var links = await db.Queryable<LcDocLink>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.IsActive
                         && l.ToPage == req.PageCode && l.ToId == req.RecordId && l.FromPage == targetPageCode)
                .ToListAsync(ct);

            if (req.LineId is > 0)
            {
                links = links.Where(l => !l.ToLineId.HasValue || l.ToLineId == req.LineId).ToList();
            }
            linkedIds = links.Select(l => l.FromId).Distinct().ToList();
        }
        else
        {
            var links = await db.Queryable<LcDocLink>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.IsActive
                         && l.FromPage == req.PageCode && l.FromId == req.RecordId && l.ToPage == targetPageCode)
                .ToListAsync(ct);

            if (req.LineId is > 0)
            {
                links = links.Where(l => !l.FromLineId.HasValue || l.FromLineId == req.LineId).ToList();
            }
            linkedIds = links.Select(l => l.ToId).Distinct().ToList();
        }

        if (linkedIds.Count == 0)
            return false;

        var (_, targetConfig) = await LoadPublishedPageAsync(targetPageCode, ct);
        var targetSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(targetPageCode, targetConfig, systemSourceRegistry);
        var targetTable = QuoteIdent(targetSchema.PhysicalTable);

        var pars = new List<SugarParameter>
        {
            new("@tenantId", tenantId),
            new("@minStatus", minStatus)
        };
        var inNames = BuildIdParams(linkedIds, pars);

        var statusPredicate = LowCodeTableSchemaHelper.HasDocStatusColumn(targetConfig, targetSchema.SystemSource)
            ? " AND \"doc_status\" >= @minStatus"
            : string.Empty;

        var count = await db.Ado.GetIntAsync(
            $"SELECT COUNT(1) FROM {targetTable} WHERE \"id\" IN ({string.Join(", ", inNames)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0{statusPredicate}",
            pars.ToArray());

        return count > 0;
    }

    private async Task EnsureNoActiveDownstreamLinksAsync(
        string pageCode,
        IReadOnlyList<long> ids,
        long tenantId,
        string actionName,
        CancellationToken ct)
    {
        if (ids.Count == 0)
            return;

        var links = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.IsActive && !l.IsSuperseded
                     && l.FromPage == pageCode && ids.Contains(l.FromId))
            .ToListAsync(ct);

        var distinctCount = links.Select(l => (l.ToPage.ToLowerInvariant(), l.ToId)).Distinct().Count();
        if (distinctCount > 0)
        {
            throw new BizException($"已被 {distinctCount} 张下游单据引用，请先处理或删除下游单据", 422, 422);
        }
    }

    private async Task<PipelineCommandResult?> TryReplayIdempotentAsync(
        long tenantId,
        long userId,
        string pageCode,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        CancellationToken ct)
    {
        var key = idempotencyKey?.Trim();
        var dedup = bizDedupKey?.Trim();
        if (string.IsNullOrEmpty(key) && string.IsNullOrEmpty(dedup))
            return null;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        LcCommandRequest? existing = null;
        if (!string.IsNullOrEmpty(key))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.UserId == userId && r.IdempotencyKey == key && r.ExpireAt > now)
                .FirstAsync(ct);
        }

        if (existing is null && !string.IsNullOrEmpty(dedup))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.PageCode == pageCode
                         && r.CommandType == commandType && r.BizDedupKey == dedup && r.ExpireAt > now)
                .FirstAsync(ct);
        }

        if (existing is null || string.IsNullOrWhiteSpace(existing.ResultJson))
            return null;

        object? data;
        try
        {
            var el = JsonSerializer.Deserialize<JsonElement>(existing.ResultJson, JsonOptions);
            if (el.ValueKind == JsonValueKind.Object)
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(existing.ResultJson, JsonOptions)
                    ?? new Dictionary<string, object?>(StringComparer.Ordinal);
                dict["duplicated"] = true;
                data = dict;
            }
            else
            {
                data = el;
            }
        }
        catch (JsonException)
        {
            data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["duplicated"] = true };
        }

        return new PipelineCommandResult
        {
            Data = data,
            Duplicated = true
        };
    }

    private async Task SaveIdempotentSnapshotAsync(
        long tenantId,
        long orgId,
        long userId,
        string pageCode,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        object? resultObj,
        DateTime now,
        CancellationToken ct)
    {
        var key = idempotencyKey?.Trim();
        var dedup = bizDedupKey?.Trim();
        if (string.IsNullOrEmpty(key) && string.IsNullOrEmpty(dedup))
            return;

        var effectiveKey = string.IsNullOrEmpty(key) ? $"biz:{pageCode}:{commandType}:{dedup}" : key;

        await db.Deleteable<LcCommandRequest>()
            .Where(r => r.TenantId == tenantId && r.UserId == userId && r.IdempotencyKey == effectiveKey && r.ExpireAt <= now)
            .ExecuteCommandAsync(ct);

        var snapshot = new LcCommandRequest
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            UserId = userId,
            IdempotencyKey = effectiveKey,
            PageCode = pageCode,
            CommandType = commandType,
            BizDedupKey = dedup,
            ResultJson = JsonSerializer.Serialize(resultObj ?? new { ok = true }, JsonOptions),
            HttpStatusCode = 200,
            ExpireAt = now.AddHours(24)
        };

        await db.Insertable(snapshot).ExecuteCommandAsync(ct);
    }

    // ==================== 落库实现（auto & system ext_*） ====================

    private sealed record DocumentNumberingOverride(string RuleCode, string FallbackPattern);

    /// <summary>
    /// 识别绑定通用单据内核的系统页面，并返回与内核 <c>DocumentCommandService</c> 完全一致的单据编号规则。
    /// 只有单头 doc_no 流水字段使用该覆盖值；其他低代码流水字段仍保持页面/字段独立命名空间。
    /// </summary>
    private DocumentNumberingOverride? ResolveDocumentNumberingOverride(PageConfig config)
    {
        if (!string.Equals(config.Basic?.Storage, "system", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(config.Basic?.SystemSource)
            || docTypeRegistry is null
            || !docTypeRegistry.TryGet(config.Basic.SystemSource, out var definition))
        {
            return null;
        }

        var ruleCode = string.IsNullOrWhiteSpace(definition.NumberRule)
            ? $"doc_{definition.Code}"
            : definition.NumberRule.Trim();
        var fallbackPattern = string.IsNullOrWhiteSpace(definition.DefaultNumberPattern)
            ? $"{definition.Code.ToUpperInvariant()}-{{yyyyMMdd}}-{{seq:4}}"
            : definition.DefaultNumberPattern.Trim();

        return new DocumentNumberingOverride(ruleCode, fallbackPattern);
    }

    private async Task GenerateSerialFieldsAsync(
        string pageCode,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        ValidatedSavePayload payload,
        long tenantId,
        long userId,
        CancellationToken ct)
    {
        var documentNumberingOverride = ResolveDocumentNumberingOverride(config);

        foreach (var fieldCode in payload.PendingHeaderSerialFields)
        {
            var field = config.Header.Fields.First(f => f.Code == fieldCode);
            var template = ResolveSerialTemplate(field);
            var col = LowCodeTableSchemaHelper.GetPhysicalColumnName(field.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            var tbl = QuoteIdent(headerSchema.PhysicalTable);
            var useDocumentNumbering = documentNumberingOverride is not null
                && string.Equals(field.Code, "doc_no", StringComparison.OrdinalIgnoreCase);
            var generated = await serialGenerator.NextAsync(
                tenantId,
                pageCode,
                field.Code,
                template,
                userId,
                ct,
                existsCheckAsync: async (candidate, _) =>
                {
                    var cnt = await db.Ado.GetIntAsync(
                        $"SELECT COUNT(1) FROM {tbl} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {QuoteIdent(col)} = @val",
                        new[] { new SugarParameter("@tenantId", tenantId), new SugarParameter("@val", candidate) });
                    return cnt > 0;
                },
                ruleCodeOverride: useDocumentNumbering ? documentNumberingOverride!.RuleCode : null,
                fallbackPatternOverride: useDocumentNumbering ? documentNumberingOverride!.FallbackPattern : null);
            payload.HeaderValues[field.Code] = generated;
        }

        foreach (var detail in config.Details ?? [])
        {
            if (string.Equals(detail.Kind, "record", StringComparison.Ordinal))
                continue;

            var detailSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
            var dTbl = QuoteIdent(detailSchema.PhysicalTable);
            var rows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];

            foreach (var row in rows)
            {
                foreach (var fieldCode in row.PendingSerialFields)
                {
                    var field = detail.Fields.First(f => f.Code == fieldCode);
                    var template = ResolveSerialTemplate(field);
                    var col = LowCodeTableSchemaHelper.GetPhysicalColumnName(field.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
                    var generated = await serialGenerator.NextAsync(
                        tenantId,
                        $"{pageCode}_{detail.Code}",
                        field.Code,
                        template,
                        userId,
                        ct,
                        existsCheckAsync: async (candidate, _) =>
                        {
                            var cnt = await db.Ado.GetIntAsync(
                                $"SELECT COUNT(1) FROM {dTbl} WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {QuoteIdent(col)} = @val",
                                new[] { new SugarParameter("@tenantId", tenantId), new SugarParameter("@val", candidate) });
                            return cnt > 0;
                        });
                    row.Values[field.Code] = generated;
                }
            }
        }
    }

    private async Task<List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row, int RowNo)>> InsertAutoHeaderAndDetailsAsync(
        string pageCode,
        PageConfig config,
        long newId,
        ValidatedSavePayload payload,
        long tenantId,
        long orgId,
        long userId,
        DateTime now)
    {
        var hasAudit = LowCodeTableSchemaHelper.IsAuditEnabled(config);
        var cols = new List<string>
        {
            "\"id\"", "\"tenant_id\"", "\"org_id\"", "\"created_by\"", "\"created_at\"",
            "\"updated_by\"", "\"updated_at\"", "\"is_deleted\"", "\"version\"", "\"progress\""
        };
        var paramNames = new List<string>
        {
            "@id", "@tenant_id", "@org_id", "@created_by", "@created_at",
            "@updated_by", "@updated_at", "@is_deleted", "@version", "@progress"
        };
        var pars = new List<SugarParameter>
        {
            new("@id", newId),
            new("@tenant_id", tenantId),
            new("@org_id", orgId),
            new("@created_by", userId),
            new("@created_at", now),
            new("@updated_by", userId),
            new("@updated_at", now),
            new("@is_deleted", false),
            new("@version", 1),
            new("@progress", 0)
        };

        if (hasAudit)
        {
            cols.Add("\"doc_status\"");
            paramNames.Add("@doc_status");
            pars.Add(new SugarParameter("@doc_status", 0));

            cols.Add("\"no_source\"");
            paramNames.Add("@no_source");
            pars.Add(new SugarParameter("@no_source", false));
        }

        var idx = 0;
        var writtenCols = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in config.Header?.Fields ?? [])
        {
            writtenCols.Add(field.Code);
            cols.Add(QuoteIdent(field.Code));
            var pName = $"@f_{idx++}";
            paramNames.Add(pName);
            payload.HeaderValues.TryGetValue(field.Code, out var val);
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        foreach (var sf in config.StatusFields ?? [])
        {
            if (!writtenCols.Add(sf.Code))
                continue;
            cols.Add(QuoteIdent(sf.Code));
            var pName = $"@sf_{idx++}";
            paramNames.Add(pName);
            payload.HeaderValues.TryGetValue(sf.Code, out var val);
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        var sql = $"INSERT INTO {QuoteIdent($"lc_{pageCode}")} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", paramNames)})";
        await db.Ado.ExecuteCommandAsync(sql, pars.ToArray());

        var inserted = new List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row, int RowNo)>();
        foreach (var detail in config.Details ?? [])
        {
            if (string.Equals(detail.Kind, "record", StringComparison.Ordinal))
                continue;

            var detailRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
            for (var rIdx = 0; rIdx < detailRows.Count; rIdx++)
            {
                var row = detailRows[rIdx];
                var dId = await InsertAutoDetailRowAsync(pageCode, detail, newId, row, tenantId, orgId, userId, now);
                inserted.Add((detail, dId, row, rIdx + 1));
            }
        }

        return inserted;
    }

    private async Task<List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row, int RowNo)>> UpdateAutoHeaderAndDetailsAsync(
        string pageCode,
        PageConfig config,
        long id,
        ValidatedSavePayload payload,
        long tenantId,
        long orgId,
        long userId,
        DateTime now)
    {
        var setClauses = new List<string>
        {
            "\"updated_by\" = @updatedBy",
            "\"updated_at\" = @updatedAt",
            "\"version\" = \"version\" + 1"
        };
        var pars = new List<SugarParameter>
        {
            new("@updatedBy", userId),
            new("@updatedAt", now),
            new("@id", id),
            new("@tenantId", tenantId)
        };

        var idx = 0;
        foreach (var field in config.Header?.Fields ?? [])
        {
            var pName = $"@f_{idx++}";
            setClauses.Add($"{QuoteIdent(field.Code)} = {pName}");
            payload.HeaderValues.TryGetValue(field.Code, out var val);
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        var headerSql = $"UPDATE {QuoteIdent($"lc_{pageCode}")} SET {string.Join(", ", setClauses)} WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";
        await db.Ado.ExecuteCommandAsync(headerSql, pars.ToArray());

        var inserted = new List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row, int RowNo)>();
        foreach (var detail in config.Details ?? [])
        {
            if (string.Equals(detail.Kind, "record", StringComparison.Ordinal))
                continue;

            var deletedIds = payload.DeletedDetailIds.GetValueOrDefault(detail.Code) ?? [];
            if (deletedIds.Count > 0)
            {
                var delPars = new List<SugarParameter>
                {
                    new("@updatedBy", userId),
                    new("@updatedAt", now),
                    new("@headerId", id),
                    new("@tenantId", tenantId)
                };
                var inNames = BuildIdParams(deletedIds, delPars);
                var delSql =
                    $"UPDATE {QuoteIdent($"lc_{pageCode}_{detail.Code}")} " +
                    "SET \"is_deleted\" = 1, \"updated_by\" = @updatedBy, \"updated_at\" = @updatedAt " +
                    $"WHERE \"id\" IN ({string.Join(", ", inNames)}) AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";
                await db.Ado.ExecuteCommandAsync(delSql, delPars.ToArray());
            }

            var detailRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
            for (var rIdx = 0; rIdx < detailRows.Count; rIdx++)
            {
                var row = detailRows[rIdx];
                if (row.IsNew)
                {
                    var dId = await InsertAutoDetailRowAsync(pageCode, detail, id, row, tenantId, orgId, userId, now);
                    inserted.Add((detail, dId, row, rIdx + 1));
                }
                else
                {
                    var updClauses = new List<string>
                    {
                        "\"sort\" = @sort",
                        "\"updated_by\" = @updatedBy",
                        "\"updated_at\" = @updatedAt",
                        "\"version\" = \"version\" + 1"
                    };
                    var updPars = new List<SugarParameter>
                    {
                        new("@sort", row.Sort),
                        new("@updatedBy", userId),
                        new("@updatedAt", now),
                        new("@detailId", row.Id!.Value),
                        new("@headerId", id),
                        new("@tenantId", tenantId)
                    };

                    var dIdx = 0;
                    foreach (var df in detail.Fields ?? [])
                    {
                        var pName = $"@df_{dIdx++}";
                        updClauses.Add($"{QuoteIdent(df.Code)} = {pName}");
                        row.Values.TryGetValue(df.Code, out var dVal);
                        updPars.Add(new SugarParameter(pName, dVal ?? DBNull.Value));
                    }

                    var updSql =
                        $"UPDATE {QuoteIdent($"lc_{pageCode}_{detail.Code}")} SET {string.Join(", ", updClauses)} " +
                        "WHERE \"id\" = @detailId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";
                    await db.Ado.ExecuteCommandAsync(updSql, updPars.ToArray());
                }
            }
        }

        return inserted;
    }

    private async Task<long> InsertAutoDetailRowAsync(
        string pageCode,
        DetailTableConfig detail,
        long headerId,
        NormalizedDetailRow row,
        long tenantId,
        long orgId,
        long userId,
        DateTime now)
    {
        var detailId = SnowFlakeSingle.Instance.NextId();
        var cols = new List<string>
        {
            "\"id\"", "\"tenant_id\"", "\"org_id\"", "\"created_by\"", "\"created_at\"",
            "\"updated_by\"", "\"updated_at\"", "\"is_deleted\"", "\"header_id\"", "\"sort\"", "\"version\"", "\"progress\""
        };
        var paramNames = new List<string>
        {
            "@id", "@tenant_id", "@org_id", "@created_by", "@created_at",
            "@updated_by", "@updated_at", "@is_deleted", "@header_id", "@sort", "@version", "@progress"
        };
        var pars = new List<SugarParameter>
        {
            new("@id", detailId),
            new("@tenant_id", tenantId),
            new("@org_id", orgId),
            new("@created_by", userId),
            new("@created_at", now),
            new("@updated_by", userId),
            new("@updated_at", now),
            new("@is_deleted", false),
            new("@header_id", headerId),
            new("@sort", row.Sort),
            new("@version", 1),
            new("@progress", 0)
        };

        var idx = 0;
        foreach (var field in detail.Fields ?? [])
        {
            cols.Add(QuoteIdent(field.Code));
            var pName = $"@d_{idx++}";
            paramNames.Add(pName);
            row.Values.TryGetValue(field.Code, out var val);
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        var sql = $"INSERT INTO {QuoteIdent($"lc_{pageCode}_{detail.Code}")} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", paramNames)})";
        await db.Ado.ExecuteCommandAsync(sql, pars.ToArray());
        return detailId;
    }

    private async Task PersistSystemExtensionColumnsAsync(
        PageConfig config,
        long recordId,
        long tenantId,
        ValidatedSavePayload payload)
    {
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var extHeaderClauses = new List<string>();
        var hdrPars = new List<SugarParameter>
        {
            new("@id", recordId),
            new("@tenantId", tenantId)
        };

        var hIdx = 0;
        var seenHdr = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in config.Header?.Fields ?? [])
        {
            if (headerSchema.SystemFieldCodes.Contains(field.Code) || PageConfigValidator.IsReservedColumnName(field.Code))
                continue;
            seenHdr.Add(field.Code);
            var extCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(field.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            var pName = $"@eh_{hIdx++}";
            extHeaderClauses.Add($"{QuoteIdent(extCol)} = {pName}");
            hdrPars.Add(new SugarParameter(pName, payload.HeaderValues.GetValueOrDefault(field.Code) ?? DBNull.Value));
        }

        foreach (var sf in config.StatusFields ?? [])
        {
            if (headerSchema.SystemFieldCodes.Contains(sf.Code) || PageConfigValidator.IsReservedColumnName(sf.Code) || !seenHdr.Add(sf.Code))
                continue;
            var extCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            var pName = $"@eh_{hIdx++}";
            extHeaderClauses.Add($"{QuoteIdent(extCol)} = {pName}");
            hdrPars.Add(new SugarParameter(pName, payload.HeaderValues.GetValueOrDefault(sf.Code) ?? DBNull.Value));
        }

        if (extHeaderClauses.Count > 0)
        {
            await db.Ado.ExecuteCommandAsync(
                $"UPDATE {QuoteIdent(headerSchema.PhysicalTable)} SET {string.Join(", ", extHeaderClauses)} WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                hdrPars.ToArray());
        }

        foreach (var detail in config.Details ?? [])
        {
            var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
            var extFields = (detail.Fields ?? []).Where(f => (!dSchema.SystemFieldCodes.Contains(f.Code) && !PageConfigValidator.IsReservedColumnName(f.Code))).ToList();
            if (extFields.Count == 0)
                continue;

            var rows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
            if (rows.Count == 0)
                continue;

            var persistedRows = await LoadRawDetailRowsAsync(config, detail.Code, recordId, tenantId);
            var count = Math.Min(rows.Count, persistedRows.Count);
            for (var i = 0; i < count; i++)
            {
                var lineId = Convert.ToInt64(persistedRows[i]["id"], CultureInfo.InvariantCulture);
                var dClauses = new List<string>();
                var dPars = new List<SugarParameter>
                {
                    new("@lineId", lineId),
                    new("@headerId", recordId),
                    new("@tenantId", tenantId)
                };
                var dIdx = 0;
                foreach (var df in extFields)
                {
                    var extCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(df.Code, dSchema.IsSystemStorage, dSchema.SystemFieldCodes);
                    var pName = $"@ed_{dIdx++}";
                    dClauses.Add($"{QuoteIdent(extCol)} = {pName}");
                    dPars.Add(new SugarParameter(pName, rows[i].Values.GetValueOrDefault(df.Code) ?? DBNull.Value));
                }

                await db.Ado.ExecuteCommandAsync(
                    $"UPDATE {QuoteIdent(dSchema.PhysicalTable)} SET {string.Join(", ", dClauses)} WHERE \"id\" = @lineId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                    dPars.ToArray());
            }
        }
    }

    private async Task InsertSourceDocLinksAsync(
        SourceLinkInput sourceLink,
        string toPageCode,
        PageConfig config,
        long toHeaderId,
        long tenantId,
        long orgId,
        CancellationToken ct)
    {
        var actionName = string.IsNullOrWhiteSpace(sourceLink.Action) ? "openPage" : sourceLink.Action;
        if (sourceLink.LineLinks is { Count: > 0 } lineLinks)
        {
            List<Dictionary<string, object?>>? savedRows = null;
            if (config.Details.Count > 0)
            {
                savedRows = await LoadRawDetailRowsAsync(config, config.Details[0].Code, toHeaderId, tenantId);
            }

            var links = new List<LcDocLink>(lineLinks.Count);
            foreach (var ll in lineLinks)
            {
                long? toLineId = null;
                if (savedRows is not null && ll.TargetRowIndex is >= 0 && ll.TargetRowIndex.Value < savedRows.Count)
                {
                    toLineId = Convert.ToInt64(savedRows[ll.TargetRowIndex.Value]["id"], CultureInfo.InvariantCulture);
                }

                links.Add(new LcDocLink
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    FromPage = sourceLink.FromPage,
                    FromId = ll.FromId > 0 ? ll.FromId : sourceLink.FromId,
                    FromLineId = ll.FromLineId,
                    ToPage = toPageCode,
                    ToId = toHeaderId,
                    ToLineId = toLineId,
                    Qty = ll.Qty,
                    RuleCode = sourceLink.RuleCode,
                    Action = actionName,
                    IsActive = true
                });
            }

            await db.Insertable(links).ExecuteCommandAsync(ct);
            return;
        }

        await db.Insertable(new LcDocLink
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            FromPage = sourceLink.FromPage,
            FromId = sourceLink.FromId,
            FromLineId = sourceLink.FromLineId,
            ToPage = toPageCode,
            ToId = toHeaderId,
            ToLineId = null,
            Qty = sourceLink.Qty,
            RuleCode = sourceLink.RuleCode,
            Action = actionName,
            IsActive = true
        }).ExecuteCommandAsync(ct);
    }

    private async Task SoftDeleteAutoRecordsAsync(
        string pageCode,
        PageConfig config,
        IReadOnlyList<long> ids,
        long tenantId,
        long userId,
        DateTime now)
    {
        var hdrPars = new List<SugarParameter>
        {
            new("@updatedBy", userId),
            new("@updatedAt", now),
            new("@tenantId", tenantId)
        };
        var hdrInNames = BuildIdParams(ids, hdrPars);

        await db.Ado.ExecuteCommandAsync(
            $"UPDATE {QuoteIdent($"lc_{pageCode}")} SET \"is_deleted\" = 1, \"updated_by\" = @updatedBy, \"updated_at\" = @updatedAt " +
            $"WHERE \"id\" IN ({string.Join(", ", hdrInNames)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            hdrPars.ToArray());

        foreach (var detail in config.Details ?? [])
        {
            var dPars = new List<SugarParameter>
            {
                new("@updatedBy", userId),
                new("@updatedAt", now),
                new("@tenantId", tenantId)
            };
            var dInNames = BuildIdParams(ids, dPars);

            await db.Ado.ExecuteCommandAsync(
                $"UPDATE {QuoteIdent($"lc_{pageCode}_{detail.Code}")} SET \"is_deleted\" = 1, \"updated_by\" = @updatedBy, \"updated_at\" = @updatedAt " +
                $"WHERE \"header_id\" IN ({string.Join(", ", dInNames)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                dPars.ToArray());
        }
    }

    // ==================== 数据加载、权限、校验与日志工具 ====================

    private LowCodeRuntimeValidator CreateValidator()
        => new(db, currentUser, ruleEngine, systemSourceRegistry, referenceLoader, optionsService);

    private ISystemPageWriter? ResolveSystemWriterIfNeeded(PageConfig config)
    {
        if (!string.Equals(config.Basic?.Storage, "system", StringComparison.OrdinalIgnoreCase))
            return null;

        var code = config.Basic?.SystemSource;
        if (string.IsNullOrWhiteSpace(code) || systemSourceRegistry is null)
            throw new BizException($"系统表页面 '{config.Basic?.Code}' 未找到有效数据源 '{code}'", 400, 400);

        return systemSourceRegistry.GetWriter(code)
            ?? throw new BizException($"系统数据源 '{code}' 未注册写入适配器", 400, 400);
    }

    private async Task ExecuteWithLockAsync(bool useExistingTransaction, Func<Task> action, CancellationToken ct)
    {
        if (useExistingTransaction && db.Ado.Transaction is not null)
        {
            await action();
            return;
        }

        await dbLockManager.ExecuteImmediateAsync(db, action, ct);
    }

    private async Task ExecuteSideEffectsAsync(CommandPipelineContext ctx, CancellationToken ct)
    {
        foreach (var handler in sideEffectHandlers)
        {
            await handler.ExecuteAsync(ctx, ct);
        }
    }

    private async Task EnqueuePendingOutboxAsync(IReadOnlyList<OutboxEnqueueItem> items, CancellationToken ct)
    {
        if (outboxService is null || items.Count == 0)
            return;

        foreach (var item in items)
        {
            await outboxService.EnqueueAsync(item.Type, item.Payload, item.BizKey, ct);
        }
    }

    private void FlushQueuedLogs(
        bool useExistingTransaction,
        List<DiffLogEntry>? externalDiffLogs,
        List<DiffLogEntry> pendingDiffLogs,
        List<OpLogEntry> pendingOpLogs)
    {
        if (useExistingTransaction)
        {
            if (externalDiffLogs is not null)
                externalDiffLogs.AddRange(pendingDiffLogs);
            return;
        }

        foreach (var diff in pendingDiffLogs)
        {
            logQueue.Enqueue(diff);
        }
        foreach (var op in pendingOpLogs)
        {
            logQueue.Enqueue(op);
        }
    }

    private async Task EnsureNotHeldIfBlockedAsync(
        string pageCode,
        IReadOnlyList<long> ids,
        long tenantId,
        bool isBlockedWhenHeld,
        CancellationToken ct)
    {
        if (!isBlockedWhenHeld || ids.Count == 0)
            return;

        var activeHold = await db.Queryable<LcHold>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.PageCode == pageCode && ids.Contains(h.RecordId) && h.IsActive)
            .FirstAsync(ct);

        if (activeHold is not null)
        {
            throw new BizException($"单据已挂起，不允许执行当前操作（原因：{activeHold.Reason}）", 422, 422);
        }
    }

    private static PageActionConfig ResolveAndValidateActionExists(PageConfig config, string actionCode)
    {
        var actionConfig = config.Actions.FirstOrDefault(a => string.Equals(a.Code, actionCode, StringComparison.Ordinal))
            ?? throw new BizException($"页面 '{config.Basic.Code}' 未配置操作 '{actionCode}'", 404, 404);

        if (!actionConfig.Enabled)
        {
            throw new BizException($"操作 '{actionConfig.Label}' 已停用", 422, 422);
        }

        return actionConfig;
    }

    private static void ValidateActionScopeCount(PageActionConfig actionConfig, int count)
    {
        switch (actionConfig.Scope)
        {
            case "row":
            case "detailToolbar":
                if (count != 1)
                    throw new BizException($"操作 '{actionConfig.Label}' 仅支持对单条记录执行", 400, 400);
                break;
            case "batch":
                if (count == 0)
                    throw new BizException($"操作 '{actionConfig.Label}' 至少需要选择一条记录", 400, 400);
                break;
        }
    }

    private IPageAction? ResolveAndValidatePluginWhitelist(string pageCode, PageActionConfig actionConfig)
    {
        var handler = actionConfig.Handler?.Trim() ?? string.Empty;
        if (!handler.StartsWith("plugin.", StringComparison.Ordinal))
            return null;

        var pluginKey = handler["plugin.".Length..];
        var registered = extensibilityRegistry.ResolveAction(pageCode, handler)
            ?? extensibilityRegistry.ResolveAction(pageCode, pluginKey)
            ?? extensibilityRegistry.ResolveAction(pageCode, actionConfig.Code);

        if (registered is null)
        {
            throw new BizException($"操作插件 '{handler}' 未在服务端白名单中注册", 403, 403);
        }

        return registered;
    }

    private async Task EnsureActionPermissionAsync(
        long userId,
        long tenantId,
        string pageCode,
        PageActionConfig actionConfig,
        CancellationToken ct)
    {
        await Admin.Server.Features.System.Tenants.MesFeatureGuard.EnsurePageAllowedForTenantAsync(db, tenantId, pageCode, ct);

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        var basePerm = ResolveDerivedPermission(actionConfig);
        var hasPerm = string.Equals(actionConfig.Handler, "builtin.flow.reopen", StringComparison.Ordinal)
            ? perms.Contains($"lc:{pageCode}:{basePerm}")
              || perms.Contains($"lc:{pageCode}:audit")
              || perms.Contains($"lc:{pageCode}:reopen")
            : perms.Contains($"lc:{pageCode}:{basePerm}");
        if (!hasPerm)
        {
            throw new BizException($"当前用户无权执行操作 '{actionConfig.Label}'", 403, 403);
        }

        if (actionConfig.Standalone && !perms.Contains($"lc:{pageCode}:action:{actionConfig.Code}"))
        {
            throw new BizException($"当前用户无独立操作权限 'lc:{pageCode}:action:{actionConfig.Code}'", 403, 403);
        }
    }

    private async Task EnsureAnyActionPermissionAsync(
        long userId,
        long tenantId,
        string pageCode,
        IReadOnlyList<string> candidateActions,
        CancellationToken ct)
    {
        await Admin.Server.Features.System.Tenants.MesFeatureGuard.EnsurePageAllowedForTenantAsync(db, tenantId, pageCode, ct);

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin || TransitionRuntimeExecutionScope.Current?.SkipPermissionCheck == true)
            return;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        if (!candidateActions.Any(a => perms.Contains($"lc:{pageCode}:{a}")))
        {
            throw new BizException($"无权执行操作 lc:{pageCode}:{candidateActions[0]}", 403, 403);
        }
    }

    private static string ResolveDerivedPermission(PageActionConfig actionConfig)
    {
        if (!string.IsNullOrWhiteSpace(actionConfig.Permission))
            return actionConfig.Permission.Trim();

        return actionConfig.Handler switch
        {
            "builtin.view" or "builtin.trace" => "select",
            "builtin.new" or "openPage" or "convert" => "create",
            "builtin.edit" => "update",
            "builtin.delete" => "delete",
            "builtin.import" => "import",
            "builtin.export" => "export",
            "builtin.flow.confirm" or "builtin.flow.audit" or "builtin.flow.reject"
                or "builtin.flow.close" or "builtin.flow.reopen" => "audit",
            "builtin.flow.unconfirm" or "builtin.flow.unaudit" or "builtin.revokeLine" => "unaudit",
            _ => "other"
        };
    }

    private bool EvaluateEnabledWhen(JsonElement enabledWhen, RuleEvalContext evalCtx)
    {
        var node = BuildRuleEvalJsonNode(evalCtx);
        return ruleEngine.EvaluateCondition(enabledWhen, node);
    }

    private async Task<bool> ResolveAutoAuditAsync(PageConfig config, IParamSnapshot paramSnapshot, CancellationToken ct)
    {
        if (config.Basic?.AutoAudit is not { } autoEl)
            return false;

        if (autoEl.ValueKind == JsonValueKind.True)
            return true;
        if (autoEl.ValueKind == JsonValueKind.False)
            return false;

        if (autoEl.ValueKind == JsonValueKind.Object && autoEl.TryGetProperty("param", out var paramEl) && paramEl.ValueKind == JsonValueKind.String)
        {
            var key = paramEl.GetString();
            if (string.IsNullOrWhiteSpace(key))
                return false;

            var raw = await paramSnapshot.GetRawAsync(key, new ParamResolveContext(), ct);
            var str = raw?.Trim();
            return string.Equals(str, "true", StringComparison.OrdinalIgnoreCase) || str == "1";
        }

        return false;
    }

    private static (string Handler, string Label, string Stage) ResolveFlowHandlerFromTransition(int fromStatus, int toStatus, PageConfig config)
    {
        return (fromStatus, toStatus) switch
        {
            (0, 1) => ("builtin.flow.confirm", "确认", "confirm"),
            (1, 0) => ("builtin.flow.unconfirm", "取消确认", "unaudit"),
            (1, 2) => ("builtin.flow.audit", "审核", "audit"),
            (2, 1) => ("builtin.flow.unaudit", "反审核", "unaudit"),
            (2, 3) => ("builtin.flow.close", "关闭", "action"),
            (0, 3) when !LowCodeTableSchemaHelper.IsAuditEnabled(config) => ("builtin.flow.close", "关闭", "action"),
            (3, 2) when LowCodeTableSchemaHelper.IsAuditEnabled(config) => ("builtin.flow.reopen", "重新打开", "action"),
            (3, 0) when !LowCodeTableSchemaHelper.IsAuditEnabled(config) => ("builtin.flow.reopen", "重新打开", "action"),
            _ => throw new BizException($"不允许从状态 {fromStatus} 流转到 {toStatus}", 422, 422)
        };
    }

    private static int ResolveTargetStatusForFlowHandler(string handler, int currentStatus, PageConfig config)
    {
        var auditEnabled = LowCodeTableSchemaHelper.IsAuditEnabled(config);
        return handler switch
        {
            "builtin.flow.confirm" => currentStatus == 0 && auditEnabled ? 1
                : throw new BizException("仅启用审核且处于待确认状态的单据可执行确认", 422, 422),
            "builtin.flow.unconfirm" => currentStatus == 1 && auditEnabled ? 0
                : throw new BizException("仅已确认状态的单据可执行取消确认", 422, 422),
            "builtin.flow.audit" => currentStatus == 1 && auditEnabled ? 2
                : throw new BizException("仅已确认状态的单据可执行审核", 422, 422),
            "builtin.flow.unaudit" => currentStatus == 2 && auditEnabled ? 1
                : throw new BizException("仅已审核状态的单据可执行反审核", 422, 422),
            "builtin.flow.reject" => currentStatus == 1 && auditEnabled ? 0
                : throw new BizException("仅已确认状态的单据可执行驳回", 422, 422),
            "builtin.flow.close" when auditEnabled => currentStatus == 2 ? 3
                : throw new BizException("仅已审核状态的单据可执行关闭", 422, 422),
            "builtin.flow.close" => currentStatus == 0 ? 3
                : throw new BizException("当前状态的单据不可关闭", 422, 422),
            "builtin.flow.reopen" => currentStatus == 3 ? (auditEnabled ? 2 : 0)
                : throw new BizException("仅已关闭状态的单据可执行重新打开", 422, 422),
            _ => throw new BizException($"未知的流转处理器 '{handler}'", 400, 400)
        };
    }

    private static string ResolveStageForAction(string handler) => handler switch
    {
        "builtin.flow.confirm" => "confirm",
        "builtin.flow.audit" => "audit",
        "builtin.flow.unconfirm" or "builtin.flow.unaudit" => "unaudit",
        "builtin.delete" => "delete",
        _ => "action"
    };

    private async Task<(long UserId, long TenantId, long OrgId, IReadOnlyDictionary<string, object?> UserContext)> RequireAuthContextAsync(CancellationToken ct)
    {
        var transitionState = TransitionRuntimeExecutionScope.Current;
        long userId;
        long tenantId;
        string userName;
        long orgId;

        if (currentUser.IsAuthenticated && currentUser.UserId.HasValue)
        {
            userId = currentUser.UserId.Value;
            tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
            userName = currentUser.Account ?? string.Empty;
            orgId = currentUser.OrgId ?? 0;
        }
        else if (transitionState is { ActorUserId: > 0 })
        {
            userId = transitionState.ActorUserId.Value;
            tenantId = transitionState.ActorTenantId ?? currentTenant.TenantId ?? 0;
            userName = transitionState.ActorAccount ?? "system";
            orgId = 0;
        }
        else
        {
            throw new BizException("未认证或登录状态无效", 401, 401);
        }

        if (tenantId <= 0)
            throw new BizException("租户上下文缺失", 400, 400);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .Select(u => new { u.Name, u.OrgId })
                .FirstAsync(ct);
            if (user is not null)
            {
                userName = user.Name;
                if (orgId == 0)
                    orgId = user.OrgId;
            }
        }

        var userCtx = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = userId,
            ["account"] = currentUser.Account ?? transitionState?.ActorAccount ?? string.Empty,
            ["name"] = userName,
            ["orgId"] = orgId,
            ["tenantId"] = tenantId
        };

        return (userId, tenantId, orgId, userCtx);
    }

    private async Task EnsureActionPermissionAsync(long userId, long tenantId, string pageCode, string action, CancellationToken ct)
    {
        await Admin.Server.Features.System.Tenants.MesFeatureGuard.EnsurePageAllowedForTenantAsync(db, tenantId, pageCode, ct);

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin || TransitionRuntimeExecutionScope.Current?.SkipPermissionCheck == true)
            return;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        if (!perms.Contains($"lc:{pageCode}:{action}"))
        {
            throw new BizException($"无权执行操作 lc:{pageCode}:{action}", 403, 403);
        }
    }

    private async Task<(LcPage Page, PageConfig Config)> LoadPublishedPageAsync(string code, CancellationToken ct)
    {
        if (!PageConfigValidator.IsValidCode(code))
        {
            throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", 404, 404);
        }

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Code == code && !p.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码页面 '{code}' 不存在", 404, 404);

        if (page.Status != LcPageStatus.Published || page.PublishedVersion <= 0)
            throw new BizException($"低代码页面 '{code}' 尚未发布，不允许运行时操作", 400, 400);

        var version = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion && !v.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException($"页面 '{code}' 缺少已发布版本快照", 500, 500);

        var config = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions)
            ?? throw new BizException($"页面 '{code}' 配置快照反序列化失败", 500, 500);

        return (page, config);
    }

    private async Task<string?> ResolveHeaderTableNameByPageCodeAsync(string pageCode, CancellationToken ct)
    {
        var page = await db.Queryable<LcPage>().Where(p => p.Code == pageCode && !p.IsDeleted && p.PublishedVersion > 0).FirstAsync(ct);
        if (page is null)
            return null;
        var ver = await db.Queryable<LcPageVersion>().Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion).FirstAsync(ct);
        if (ver is null || string.IsNullOrWhiteSpace(ver.ConfigJson))
            return $"lc_{pageCode}";
        var cfg = JsonSerializer.Deserialize<PageConfig>(ver.ConfigJson, JsonOptions);
        return cfg is null ? $"lc_{pageCode}" : LowCodeTableSchemaHelper.ResolveHeaderSchema(pageCode, cfg, systemSourceRegistry).PhysicalTable;
    }

    private async Task<Dictionary<string, object?>?> LoadRawHeaderRowAsync(PageConfig config, long id, long tenantId, long userId)
    {
        var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var pars = new List<SugarParameter> { new("@id", id), new("@sys_tenant_id", tenantId) };
        var whereBuilder = new StringBuilder("\"id\" = @id AND \"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        LowCodeTableSchemaHelper.AppendDataScopePredicate(whereBuilder, pars, dataScopeContext, userId);
        LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(whereBuilder, pars, dataScopeContext, schema, config);

        var table = await db.Ado.GetDataTableAsync($"SELECT * FROM {QuoteIdent(schema.PhysicalTable)} WHERE {whereBuilder}", pars.ToArray());
        return table.Rows.Count == 0 ? null : DataRowToDictionary(table.Rows[0]);
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawHeadersByIdsAsync(PageConfig config, IReadOnlyList<long> ids, long tenantId, long userId)
    {
        var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var pars = new List<SugarParameter> { new("@sys_tenant_id", tenantId) };
        var inNames = BuildIdParams(ids, pars);
        var whereBuilder = new StringBuilder($"\"id\" IN ({string.Join(", ", inNames)}) AND \"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        LowCodeTableSchemaHelper.AppendDataScopePredicate(whereBuilder, pars, dataScopeContext, userId);
        LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(whereBuilder, pars, dataScopeContext, schema, config);

        var table = await db.Ado.GetDataTableAsync($"SELECT * FROM {QuoteIdent(schema.PhysicalTable)} WHERE {whereBuilder}", pars.ToArray());
        var list = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            list.Add(DataRowToDictionary(row));
        }
        return list;
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawDetailRowsAsync(PageConfig config, string detailCode, long headerId, long tenantId)
    {
        var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detailCode, config, systemSourceRegistry);
        var table = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {QuoteIdent(schema.PhysicalTable)} WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 ORDER BY \"sort\" ASC, \"id\" ASC",
            new[] { new SugarParameter("@headerId", headerId), new SugarParameter("@tenantId", tenantId) });

        var list = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            list.Add(DataRowToDictionary(row));
        }
        return list;
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawDetailRowsByHeaderIdsAsync(
        PageConfig config,
        string detailCode,
        IReadOnlyList<long> headerIds,
        long tenantId)
    {
        if (headerIds.Count == 0)
            return [];

        var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detailCode, config, systemSourceRegistry);
        var pars = new List<SugarParameter> { new("@tenantId", tenantId) };
        var inNames = BuildIdParams(headerIds, pars);
        var table = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {QuoteIdent(schema.PhysicalTable)} WHERE \"header_id\" IN ({string.Join(", ", inNames)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 ORDER BY \"header_id\" ASC, \"sort\" ASC, \"id\" ASC",
            pars.ToArray());

        var list = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            list.Add(DataRowToDictionary(row));
        }
        return list;
    }

    private async Task<Dictionary<string, List<Dictionary<string, object?>>>> LoadTypedDetailsAsync(PageConfig config, long headerId, long tenantId)
    {
        var dict = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var detail in config.Details ?? [])
        {
            var rawRows = await LoadRawDetailRowsAsync(config, detail.Code, headerId, tenantId);
            var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
            var typedRows = new List<Dictionary<string, object?>>(rawRows.Count);
            foreach (var rawRow in rawRows)
            {
                var typed = ReadTypedDetailRow(detail, dSchema, rawRow);
                typed["id"] = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture);
                typedRows.Add(typed);
            }
            dict[detail.Code] = typedRows;
        }
        return dict;
    }

    private Dictionary<string, object?> ReadTypedHeaderValues(PageConfig config, IReadOnlyDictionary<string, object?> rawHeader)
    {
        var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var f in config.Header?.Fields ?? [])
        {
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, schema.IsSystemStorage, schema.SystemFieldCodes);
            rawHeader.TryGetValue(physCol, out var rawCell);
            dict[f.Code] = ReadFieldCell(rawCell, f);
        }
        foreach (var sf in config.StatusFields ?? [])
        {
            if (dict.ContainsKey(sf.Code))
                continue;
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, schema.IsSystemStorage, schema.SystemFieldCodes);
            rawHeader.TryGetValue(physCol, out var rawCell);
            dict[sf.Code] = rawCell is null or DBNull ? sf.Initial : Convert.ToString(rawCell, CultureInfo.InvariantCulture);
        }
        if (!dict.ContainsKey("progress") && rawHeader.TryGetValue("progress", out var rawProgress) && rawProgress is not null and not DBNull)
        {
            dict["progress"] = ReadIntColumn(rawHeader, "progress", 0);
        }
        if (!dict.ContainsKey("doc_status") && rawHeader.TryGetValue("doc_status", out var rawDocStatus) && rawDocStatus is not null and not DBNull)
        {
            dict["doc_status"] = ReadIntColumn(rawHeader, "doc_status", 0);
        }
        return dict;
    }

    private static Dictionary<string, object?> ReadTypedDetailRow(
        DetailTableConfig detail,
        ResolvedDetailSchema detailSchema,
        IReadOnlyDictionary<string, object?> rawRow)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var f in detail.Fields ?? [])
        {
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
            rawRow.TryGetValue(physCol, out var rawCell);
            dict[f.Code] = ReadFieldCell(rawCell, f);
        }
        return dict;
    }

    private static void InitializeStatusFields(PageConfig config, IDictionary<string, object?> headerValues)
    {
        foreach (var sf in config.StatusFields ?? [])
        {
            if (!headerValues.TryGetValue(sf.Code, out var cur) || IsNullOrEmptyObj(cur))
            {
                headerValues[sf.Code] = sf.Initial;
            }
        }
    }

    private static string? ExtractDocNo(PageConfig config, IReadOnlyDictionary<string, object?> headerValues)
    {
        var serialField = (config.Header?.Fields ?? []).FirstOrDefault(LowCodeRuntimeValidator.IsSerialField);
        if (serialField is not null && headerValues.TryGetValue(serialField.Code, out var val) && val is not null)
            return Convert.ToString(val, CultureInfo.InvariantCulture);

        foreach (var candidate in new[] { "order_no", "bill_no", "doc_no", "code" })
        {
            if (headerValues.TryGetValue(candidate, out var v) && v is not null)
                return Convert.ToString(v, CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static bool TryExtractExpectedVersion(JsonElement body, out int version)
    {
        version = 0;
        foreach (var name in new[] { "version", "rowVersion" })
        {
            foreach (var prop in body.EnumerateObject())
            {
                if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var v))
                {
                    version = v;
                    return true;
                }
                if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out var vs))
                {
                    version = vs;
                    return true;
                }
            }
        }
        return false;
    }

    private static string? ResolveSerialTemplate(FieldConfig field)
    {
        if (field.Default?.Value is { ValueKind: JsonValueKind.String } el)
        {
            var customTpl = el.GetString();
            if (!string.IsNullOrWhiteSpace(customTpl))
                return customTpl.Trim();
        }
        return null;
    }

    private static LcChangeLog BuildChangeLogEntity(
        LcPage page,
        long tenantId,
        long recordId,
        string batchId,
        string tableCode,
        string tableTitle,
        string? rowKey,
        string action,
        string diffType,
        List<FieldChangeItem> changes,
        long operatorId,
        string operatorAccount,
        string operatorName,
        DateTime now) => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageId = page.Id,
            PageCode = page.Code,
            RecordId = recordId,
            BatchId = batchId,
            TableCode = tableCode,
            TableTitle = tableTitle,
            RowKey = rowKey,
            Action = action,
            DiffType = diffType,
            ChangesJson = JsonSerializer.Serialize(changes, AdminJsonOptions.Default),
            OperatorId = operatorId,
            OperatorAccount = operatorAccount,
            OperatorName = operatorName,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now
        };

    private static JsonNode BuildRuleEvalJsonNode(RuleEvalContext evalCtx)
    {
        var root = new JsonObject();
        root["head"] = ToJsonObject(evalCtx.Header);

        var detailsObj = new JsonObject();
        foreach (var (dCode, rows) in evalCtx.Details)
        {
            var arr = new JsonArray();
            foreach (var row in rows)
                arr.Add(ToJsonObject(row));
            detailsObj[dCode] = arr;

            if (!root.ContainsKey(dCode))
            {
                var cloned = new JsonArray();
                foreach (var row in rows)
                    cloned.Add(ToJsonObject(row));
                root[dCode] = cloned;
            }
        }
        root["details"] = detailsObj;

        if (evalCtx.RefData is not null)
        {
            var refObj = new JsonObject();
            foreach (var (k, v) in evalCtx.RefData)
                refObj[k] = ToJsonObject(v);
            root["ref"] = refObj;
        }
        if (evalCtx.ParamValues is not null)
            root["param"] = ToJsonObject(evalCtx.ParamValues);
        if (evalCtx.User is not null)
            root["user"] = ToJsonObject(evalCtx.User);
        if (evalCtx.Today.HasValue)
            root["today"] = evalCtx.Today.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return root;
    }

    private static JsonObject ToJsonObject(IReadOnlyDictionary<string, object?> dict)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in dict)
        {
            obj[k] = v switch
            {
                null => null,
                bool b => JsonValue.Create(b),
                int i => JsonValue.Create(i),
                long l => JsonValue.Create(l),
                decimal d => JsonValue.Create(d),
                double dbVal => JsonValue.Create(dbVal),
                DateTime dt => JsonValue.Create(dt.ToString("O", CultureInfo.InvariantCulture)),
                DateOnly dOnly => JsonValue.Create(dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                JsonNode jn => jn.DeepClone(),
                _ => JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture))
            };
        }
        return obj;
    }

    private static List<string> BuildIdParams(IReadOnlyList<long> ids, List<SugarParameter> parameters)
    {
        var names = new List<string>(ids.Count);
        var offset = parameters.Count;
        for (var i = 0; i < ids.Count; i++)
        {
            var pName = $"@id_{offset + i}";
            names.Add(pName);
            parameters.Add(new SugarParameter(pName, ids[i]));
        }
        return names;
    }

    private static Dictionary<string, object?> DataRowToDictionary(DataRow row)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DataColumn col in row.Table.Columns)
        {
            var val = row[col];
            dict[col.ColumnName] = val is DBNull ? null : val;
        }
        return dict;
    }

    private static object? ReadFieldCell(object? rawCell, FieldConfig field)
    {
        if (rawCell is null or DBNull)
            return null;

        if (field.Control == "multiSelect")
        {
            var json = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json, AdminJsonOptions.Default);
            }
            catch (JsonException)
            {
                return new List<string> { json };
            }
        }

        return field.DataType switch
        {
            "int" => Convert.ToInt32(rawCell, CultureInfo.InvariantCulture),
            "decimal" => Convert.ToDecimal(rawCell, CultureInfo.InvariantCulture),
            "bool" => rawCell switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
                _ => Convert.ToInt64(rawCell, CultureInfo.InvariantCulture) != 0
            },
            "date" => ConvertToUtcDateTime(rawCell)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "datetime" => ConvertToUtcDateTime(rawCell),
            _ => Convert.ToString(rawCell, CultureInfo.InvariantCulture)
        };
    }

    private static DateTime? ConvertToUtcDateTime(object? rawCell)
    {
        if (rawCell is null or DBNull)
            return null;
        if (rawCell is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        var str = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(str))
            return null;
        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        return null;
    }

    private void EnsureWarehouseWriteAccess(ValidatedSavePayload payload)
    {
        if (!dataScopeContext.IsFilterEnabled || dataScopeContext.Current.IsAllWarehouses)
            return;

        if (payload.HeaderValues.TryGetValue("warehouse_id", out var hwRaw)
            && TryParsePositiveWarehouseId(hwRaw, out var headerWhId)
            && !dataScopeContext.Current.HasWarehouseAccess(headerWhId))
        {
            throw new BizException("当前用户无权操作所选仓库", 403, 403);
        }

        foreach (var (_, rows) in payload.DetailRows)
        {
            foreach (var row in rows)
            {
                if (row.Values.TryGetValue("warehouse_id", out var dwRaw)
                    && TryParsePositiveWarehouseId(dwRaw, out var detailWhId)
                    && !dataScopeContext.Current.HasWarehouseAccess(detailWhId))
                {
                    throw new BizException("当前用户无权操作所选仓库", 403, 403);
                }
            }
        }
    }

    private static bool TryParsePositiveWarehouseId(object? raw, out long warehouseId)
    {
        warehouseId = 0;
        if (raw is null or DBNull)
            return false;
        if (raw is long l)
        {
            warehouseId = l;
            return l > 0;
        }
        if (raw is int i)
        {
            warehouseId = i;
            return i > 0;
        }
        return long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out warehouseId)
               && warehouseId > 0;
    }

    private async Task<bool> IsForbidSelfAuditEnabledAsync(
        IParamSnapshot paramSnapshot,
        IReadOnlyDictionary<string, object?> rowOrHeader,
        CancellationToken ct)
    {
        var warehouseId = ReadNullableLongColumn(rowOrHeader, "warehouse_id");
        try
        {
            var raw = await paramSnapshot.GetRawAsync(
                "doc.forbid_self_audit",
                new ParamResolveContext(WarehouseId: warehouseId),
                ct);
            var str = raw?.Trim();
            return string.Equals(str, "true", StringComparison.OrdinalIgnoreCase) || str == "1";
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return false;
        }
    }

    private static long? ReadNullableLongColumn(IReadOnlyDictionary<string, object?> row, string colName)
    {
        if (!row.TryGetValue(colName, out var raw) || raw is null or DBNull)
            return null;
        if (raw is long l) return l;
        if (raw is int i) return i;
        return long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static int ReadIntColumn(IReadOnlyDictionary<string, object?> row, string colName, int defaultValue)
    {
        if (!row.TryGetValue(colName, out var raw) || raw is null or DBNull)
            return defaultValue;
        return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
    }

    private static decimal ReadDecimalOrZero(object? raw)
    {
        if (raw is null or DBNull)
            return 0m;
        return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
    }

    private static bool IsNullOrEmptyObj(object? obj) => obj switch
    {
        null => true,
        string s => string.IsNullOrWhiteSpace(s),
        _ => false
    };

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
