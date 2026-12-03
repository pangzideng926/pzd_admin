using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Users.Entities;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using MiniExcelLibs;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码通用导入服务接口（模板下载、文件预览与智能映射、执行导入、映射方案 CRUD 与导入日志查询）。
/// </summary>
public interface ILowCodeImportService
{
    Task<(byte[] Content, string FileName, string ContentType)> GetTemplateAsync(
        string code,
        CancellationToken ct = default);

    Task<ImportPreviewResponse> PreviewAsync(
        string code,
        IFormFile? file,
        CancellationToken ct = default);

    Task<ImportExecuteResult> ExecuteAsync(
        string code,
        IFormFile? file,
        string? optionsJson,
        CancellationToken ct = default);

    Task<List<ImportMappingDto>> GetMappingsAsync(
        string code,
        CancellationToken ct = default);

    Task<ImportMappingDto> CreateMappingAsync(
        string code,
        SaveImportMappingRequest request,
        CancellationToken ct = default);

    Task<ImportMappingDto> UpdateMappingAsync(
        string code,
        long id,
        SaveImportMappingRequest request,
        CancellationToken ct = default);

    Task DeleteMappingAsync(
        string code,
        long id,
        CancellationToken ct = default);

    Task<PagedResult<ImportLogListItemDto>> GetLogsAsync(
        string code,
        ImportLogQueryRequest request,
        CancellationToken ct = default);

    Task<ImportLogDetailDto> GetLogByIdAsync(
        string code,
        long id,
        CancellationToken ct = default);

    Task<(byte[] Content, string FileName, string ContentType)> ExportErrorExcelAsync(
        string code,
        long id,
        CancellationToken ct = default);
}

/// <summary>
/// 低代码通用导入服务实现。
/// </summary>
public sealed class LowCodeImportService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider,
    IFieldPermissionProvider fieldPermissionProvider,
    ILowCodeRuntimeService runtimeService,
    IBackgroundLogQueue? logQueue = null,
    ILowCodeOptionsService? optionsService = null) : ILowCodeImportService
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024;
    private const int MaxImportRows = 5000;
    private const int PreviewSampleRowCount = 10;
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record ParsedFileRow(int RowNumber, Dictionary<string, object?> Cells);

    private sealed record ParsedImportFile(
        string FileName,
        List<string> Columns,
        HashSet<string> ColumnSet,
        List<ParsedFileRow> Rows);

    private sealed record ValidatedMapping(
        Dictionary<string, string> HeaderMapping,
        DetailTableConfig? DetailConfig,
        Dictionary<string, string> DetailMapping,
        string? GroupByExcelColumn);

    private sealed record ImportGroup(
        string? GroupKey,
        List<ParsedFileRow> Rows);

    public async Task<(byte[] Content, string FileName, string ContentType)> GetTemplateAsync(
        string code,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        using var table = new DataTable();

        var headerFields = GetEditableHeaderFields(config, fieldPermissions, excludeSerial: true);
        var headerLabelCounts = headerFields
            .GroupBy(f => f.Label, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        foreach (var field in headerFields)
        {
            var colName = headerLabelCounts[field.Label] > 1 || table.Columns.Contains(field.Label)
                ? $"{field.Label} ({field.Code})"
                : field.Label;
            table.Columns.Add(new DataColumn(colName, typeof(string)) { AllowDBNull = true });
        }

        var firstDetail = config.Details?.FirstOrDefault();
        if (firstDetail is not null)
        {
            var detailFields = GetEditableDetailFields(firstDetail, fieldPermissions, excludeSerial: true);
            foreach (var field in detailFields)
            {
                var colName = field.Label;
                if (table.Columns.Contains(colName))
                {
                    colName = $"{firstDetail.Title}.{field.Label}";
                }
                if (table.Columns.Contains(colName))
                {
                    colName = $"{field.Label} ({firstDetail.Code}.{field.Code})";
                }
                table.Columns.Add(new DataColumn(colName, typeof(string)) { AllowDBNull = true });
            }
        }

        if (table.Columns.Count == 0)
        {
            table.Columns.Add(new DataColumn("提示", typeof(string)) { AllowDBNull = true });
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, table);
        return (ms.ToArray(), $"{page.Code}-import-template.xlsx", ExcelContentType);
    }

    public async Task<ImportPreviewResponse> PreviewAsync(
        string code,
        IFormFile? file,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var parsed = await ParseImportFileAsync(file, ct);

        var headerFieldConfigs = GetEditableHeaderFields(config, fieldPermissions, excludeSerial: false);
        var headerDtos = headerFieldConfigs.Select(ToFieldOptionDto).ToList();

        var detailSchemas = new List<ImportDetailSchemaDto>();
        foreach (var detail in config.Details ?? [])
        {
            var editableDetailFields = GetEditableDetailFields(detail, fieldPermissions, excludeSerial: false);
            detailSchemas.Add(new ImportDetailSchemaDto
            {
                Code = detail.Code,
                Title = detail.Title,
                Fields = editableDetailFields.Select(ToFieldOptionDto).ToList()
            });
        }

        var suggestedMapping = BuildSuggestedMapping(
            parsed.Columns,
            parsed.Rows,
            headerFieldConfigs,
            config.Details?.FirstOrDefault(),
            fieldPermissions);

        return new ImportPreviewResponse
        {
            FileName = parsed.FileName,
            Columns = parsed.Columns,
            SampleRows = parsed.Rows.Take(PreviewSampleRowCount).Select(r => r.Cells).ToList(),
            TotalRows = parsed.Rows.Count,
            HeaderFields = headerDtos,
            Details = detailSchemas,
            SuggestedMapping = suggestedMapping
        };
    }

    public async Task<ImportExecuteResult> ExecuteAsync(
        string code,
        IFormFile? file,
        string? optionsJson,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        var options = ParseExecuteOptions(optionsJson);
        var isMasterDataPage = IsMasterDataPage(code, config);
        var mode = NormalizeImportMode(options.Mode, isMasterDataPage);
        var isRollbackMode = mode is "rollback" or "strict";
        var parsed = await ParseImportFileAsync(file, ct);
        if (parsed.Rows.Count == 0)
            throw new BizException("导入文件没有可导入的数据行");

        var mapping = ValidateAndResolveMapping(
            config,
            fieldPermissions,
            options.HeaderMapping,
            options.DetailCode,
            options.DetailMapping,
            options.GroupByColumn,
            parsed.ColumnSet);

        // 若映射合法且指定了 SaveMappingAs，同步保存/更新映射方案
        if (!string.IsNullOrWhiteSpace(options.SaveMappingAs))
        {
            var saveName = options.SaveMappingAs.Trim();
            if (saveName.Length > 100)
                throw new BizException("映射方案名称长度不能超过100个字符");

            var mappingConfig = new ImportMappingConfigDto
            {
                HeaderMapping = mapping.HeaderMapping,
                DetailCode = mapping.DetailConfig?.Code,
                DetailMapping = mapping.DetailMapping.Count > 0 ? mapping.DetailMapping : null,
                GroupByColumn = mapping.GroupByExcelColumn
            };

            await UpsertMappingByNameAsync(
                tenantId,
                userId,
                page,
                saveName,
                JsonSerializer.Serialize(mappingConfig, AdminJsonOptions.Default),
                ct);
        }

        var mappedHeaderFields = (config.Header?.Fields ?? [])
            .Where(f => mapping.HeaderMapping.ContainsKey(f.Code))
            .ToList();
        var mappedDetailFields = mapping.DetailConfig is null
            ? []
            : (mapping.DetailConfig.Fields ?? [])
                .Where(f => mapping.DetailMapping.ContainsKey(f.Code))
                .ToList();

        var allMappedFields = mappedHeaderFields.Concat(mappedDetailFields).ToList();
        var dictLabelToValue = await LoadDictReverseMapsAsync(allMappedFields, tenantId, ct);
        var lookupReverseMaps = await LoadLookupReverseMapsAsync(allMappedFields, ct);

        var rowErrors = new List<ImportRowErrorDto>();
        var totalRows = parsed.Rows.Count;
        var successRows = 0;

        // 1. 构造待提交分组（主从分组模式按 groupByColumn 分组，未指定时使用默认单组；单表头模式每行一组）
        var (groups, groupConstructionErrors) = BuildImportGroups(parsed.Rows, mapping);
        rowErrors.AddRange(groupConstructionErrors);

        if (isRollbackMode)
        {
            // 2. 预先执行值转换与反向标签映射，收集格式级错误
            var preparedGroups = new List<(ImportGroup Group, JsonElement Body)>();
            foreach (var group in groups)
            {
                if (TryBuildGroupJsonBody(
                        group,
                        mapping,
                        mappedHeaderFields,
                        mappedDetailFields,
                        dictLabelToValue,
                        lookupReverseMaps,
                        out var body,
                        out var conversionErrors))
                {
                    preparedGroups.Add((group, body));
                }
                else
                {
                    rowErrors.AddRange(conversionErrors);
                }
            }

            // 3. rollback / strict / 主数据模式在事务内全量校验所有行并收集全部错误，遇错全回滚
            var batchDiffLogs = new List<DiffLogEntry>();
            await db.Ado.BeginTranAsync();
            try
            {
                for (var gIdx = 0; gIdx < preparedGroups.Count; gIdx++)
                {
                    var (group, body) = preparedGroups[gIdx];
                    var savepointName = $"sp_imp_{gIdx}";
                    await CreateImportSavepointAsync(savepointName);
                    try
                    {
                        await runtimeService.CreateWithOptionsAsync(
                            code,
                            body,
                            new RuntimeCreateOptions
                            {
                                ActionName = "导入",
                                UseExistingTransaction = true,
                                SkipPermissionCheck = true,
                                ExternalDiffLogs = batchDiffLogs
                            },
                            ct);
                        await ReleaseImportSavepointAsync(savepointName);
                        successRows += group.Rows.Count;
                    }
                    catch (Exception ex) when (ex is ValidationException or BizException or SqliteException)
                    {
                        await RollbackToImportSavepointAsync(savepointName);
                        rowErrors.AddRange(MapCreateExceptionToRowErrors(group, mapping.DetailConfig?.Code, ex));
                    }
                }

                if (rowErrors.Count > 0)
                {
                    if (db.Ado.Transaction is not null)
                    {
                        await db.Ado.RollbackTranAsync();
                    }
                    successRows = 0;
                }
                else
                {
                    if (db.Ado.Transaction is not null)
                    {
                        await db.Ado.CommitTranAsync();
                    }
                    if (logQueue is not null)
                    {
                        foreach (var diffEntry in batchDiffLogs)
                        {
                            logQueue.Enqueue(diffEntry);
                        }
                    }
                }
            }
            catch
            {
                if (db.Ado.Transaction is not null)
                {
                    await db.Ado.RollbackTranAsync();
                }
                throw;
            }
        }
        else
        {
            // 2. partial 模式按行粒度执行字段转换与反向映射，剔除坏行并保留组内全部好行
            var preparedPartialGroups = new List<PreparedPartialGroup>();
            foreach (var group in groups)
            {
                if (TryPreparePartialGroup(
                        group,
                        mapping,
                        mappedHeaderFields,
                        mappedDetailFields,
                        dictLabelToValue,
                        lookupReverseMaps,
                        out var preparedGroup,
                        out var conversionErrors))
                {
                    preparedPartialGroups.Add(preparedGroup!);
                }

                if (conversionErrors.Count > 0)
                {
                    rowErrors.AddRange(conversionErrors);
                }
            }

            // 3. partial 逐组提交；遇运行时校验或业务异常时按行探针隔离坏行，将同组剩余好行重组入账
            foreach (var preparedGroup in preparedPartialGroups)
            {
                successRows += await ExecutePartialGroupAsync(
                    code,
                    preparedGroup,
                    mapping,
                    mappedHeaderFields,
                    rowErrors,
                    ct);
            }
        }

        var orderedErrors = rowErrors
            .OrderBy(e => e.RowNumber)
            .ToList();

        int failedRows;
        string status;
        if (isRollbackMode && orderedErrors.Count > 0)
        {
            successRows = 0;
            failedRows = totalRows;
            status = "Failed";
        }
        else
        {
            failedRows = Math.Max(0, totalRows - successRows);
            status = orderedErrors.Count == 0
                ? "Succeeded"
                : successRows > 0
                    ? "Partial"
                    : "Failed";
        }

        // 4. 在业务事务外持久化导入记录，确保 rollback 回滚后依然留痕
        var operatorName = await LoadOperatorNameAsync(userId, ct);
        var importLog = new LcImportLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageId = page.Id,
            PageCode = page.Code,
            FileName = parsed.FileName,
            MappingName = string.IsNullOrWhiteSpace(options.MappingName)
                ? (string.IsNullOrWhiteSpace(options.SaveMappingAs) ? null : options.SaveMappingAs.Trim())
                : options.MappingName.Trim(),
            Mode = mode,
            TotalRows = totalRows,
            SuccessRows = successRows,
            FailedRows = failedRows,
            Status = status,
            ErrorsJson = orderedErrors.Count > 0
                ? JsonSerializer.Serialize(orderedErrors, AdminJsonOptions.Default)
                : null,
            OperatorId = userId,
            OperatorAccount = currentUser.Account ?? string.Empty,
            OperatorName = operatorName
        };

        await db.Insertable(importLog).EnableDiffLogEvent().ExecuteCommandAsync(ct);

        return new ImportExecuteResult
        {
            LogId = importLog.Id,
            Status = status,
            Mode = mode,
            TotalRows = totalRows,
            SuccessRows = successRows,
            FailedRows = failedRows,
            Errors = orderedErrors
        };
    }

    public async Task<List<ImportMappingDto>> GetMappingsAsync(string code, CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);
        var (page, _) = await LoadPublishedSnapshotAsync(code, ct);

        var rows = await db.Queryable<LcImportMapping>()
            .Where(m => m.TenantId == tenantId && m.PageId == page.Id)
            .OrderByDescending(m => m.IsDefault)
            .OrderByDescending(m => m.Id)
            .ToListAsync(ct);

        return rows.Select(ToMappingDto).ToList();
    }

    public async Task<ImportMappingDto> CreateMappingAsync(
        string code,
        SaveImportMappingRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var mappingConfig = ResolveAndValidateSaveMappingRequest(config, fieldPermissions, request);
        var mappingJson = JsonSerializer.Serialize(mappingConfig, AdminJsonOptions.Default);

        var name = request.Name.Trim();
        var duplicateName = await db.Queryable<LcImportMapping>()
            .AnyAsync(m => m.TenantId == tenantId && m.PageId == page.Id && m.Name == name, ct);
        if (duplicateName)
            throw new BizException($"导入映射方案 '{name}' 已存在");

        var entity = new LcImportMapping
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageId = page.Id,
            PageCode = page.Code,
            Name = name,
            MappingJson = mappingJson,
            IsDefault = request.IsDefault,
            CreatedByUserId = userId
        };

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            if (entity.IsDefault)
            {
                await ClearDefaultMappingAsync(tenantId, page.Id, userId, excludeId: null, ct);
            }

            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        });

        return ToMappingDto(entity);
    }

    public async Task<ImportMappingDto> UpdateMappingAsync(
        string code,
        long id,
        SaveImportMappingRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        var entity = await db.Queryable<LcImportMapping>()
            .Where(m => m.Id == id && m.TenantId == tenantId && m.PageId == page.Id)
            .FirstAsync(ct)
            ?? throw new BizException("导入映射方案不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var mappingConfig = ResolveAndValidateSaveMappingRequest(config, fieldPermissions, request);
        var name = request.Name.Trim();

        var duplicateName = await db.Queryable<LcImportMapping>()
            .AnyAsync(m => m.TenantId == tenantId && m.PageId == page.Id && m.Name == name && m.Id != id, ct);
        if (duplicateName)
            throw new BizException($"导入映射方案 '{name}' 已存在");

        entity.Name = name;
        entity.MappingJson = JsonSerializer.Serialize(mappingConfig, AdminJsonOptions.Default);
        entity.IsDefault = request.IsDefault;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            if (entity.IsDefault)
            {
                await ClearDefaultMappingAsync(tenantId, page.Id, userId, excludeId: entity.Id, ct);
            }

            await db.Updateable(entity)
                .UpdateColumns(m => new
                {
                    m.Name,
                    m.MappingJson,
                    m.IsDefault,
                    m.UpdatedAt,
                    m.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        });

        return ToMappingDto(entity);
    }

    public async Task DeleteMappingAsync(string code, long id, CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);
        var (page, _) = await LoadPublishedSnapshotAsync(code, ct);

        var exists = await db.Queryable<LcImportMapping>()
            .AnyAsync(m => m.Id == id && m.TenantId == tenantId && m.PageId == page.Id, ct);
        if (!exists)
            throw new BizException("导入映射方案不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        await db.SoftDeleteByIdAsync<LcImportMapping>(id, userId);
    }

    public async Task<PagedResult<ImportLogListItemDto>> GetLogsAsync(
        string code,
        ImportLogQueryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);
        var (page, _) = await LoadPublishedSnapshotAsync(code, ct);

        var statusFilter = request.Status?.Trim();
        RefAsync<int> total = 0;

        var rows = await db.Queryable<LcImportLog>()
            .Where(l => l.TenantId == tenantId && l.PageId == page.Id)
            .WhereIF(!string.IsNullOrWhiteSpace(statusFilter), l => l.Status == statusFilter)
            .OrderByDescending(l => l.Id)
            .ToPageListAsync(request.Page, request.PageSize, total, ct);

        return new PagedResult<ImportLogListItemDto>
        {
            Items = rows.Select(ToLogListItemDto).ToList(),
            Total = total.Value,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    public async Task<ImportLogDetailDto> GetLogByIdAsync(
        string code,
        long id,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);
        var (page, _) = await LoadPublishedSnapshotAsync(code, ct);

        var log = await db.Queryable<LcImportLog>()
            .Where(l => l.Id == id && l.TenantId == tenantId && l.PageId == page.Id)
            .FirstAsync(ct)
            ?? throw new BizException("导入记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToLogDetailDto(log);
    }

    public async Task<(byte[] Content, string FileName, string ContentType)> ExportErrorExcelAsync(
        string code,
        long id,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsureImportPermissionAsync(code, userId, tenantId, ct);
        var (page, _) = await LoadPublishedSnapshotAsync(code, ct);

        var log = await db.Queryable<LcImportLog>()
            .Where(l => l.Id == id && l.TenantId == tenantId && l.PageId == page.Id)
            .FirstAsync(ct)
            ?? throw new BizException("导入记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var errors = DeserializeErrors(log.ErrorsJson);

        using var exportTable = new DataTable();
        exportTable.Columns.Add(new DataColumn("行号", typeof(int)));

        var rawColNames = new List<string>();
        var rawColSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var err in errors)
        {
            foreach (var key in err.RawRow.Keys)
            {
                if (rawColSeen.Add(key))
                {
                    rawColNames.Add(key);
                }
            }
        }

        var rawColToDataCol = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawCol in rawColNames)
        {
            var dataColName = rawCol;
            if (string.Equals(dataColName, "行号", StringComparison.Ordinal)
                || string.Equals(dataColName, "失败原因", StringComparison.Ordinal)
                || exportTable.Columns.Contains(dataColName))
            {
                dataColName = $"{rawCol} (原列)";
            }

            var suffix = 2;
            while (exportTable.Columns.Contains(dataColName))
            {
                dataColName = $"{rawCol}_{suffix++}";
            }

            exportTable.Columns.Add(new DataColumn(dataColName, typeof(string)) { AllowDBNull = true });
            rawColToDataCol[rawCol] = dataColName;
        }

        exportTable.Columns.Add(new DataColumn("失败原因", typeof(string)) { AllowDBNull = true });

        foreach (var err in errors)
        {
            var row = exportTable.NewRow();
            row["行号"] = err.RowNumber;
            foreach (var rawCol in rawColNames)
            {
                err.RawRow.TryGetValue(rawCol, out var val);
                row[rawColToDataCol[rawCol]] = val is null
                    ? DBNull.Value
                    : Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
            }
            row["失败原因"] = err.Reason;
            exportTable.Rows.Add(row);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, exportTable);
        return (ms.ToArray(), $"{page.Code}-import-errors-{id}.xlsx", ExcelContentType);
    }

    private (long UserId, long TenantId) RequireAuthenticatedContext()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        return (currentUser.UserId.Value, tenantId);
    }

    private async Task EnsureImportPermissionAsync(
        string code,
        long userId,
        long tenantId,
        CancellationToken ct)
    {
        await Admin.Server.Features.System.Tenants.MesFeatureGuard.EnsurePageAllowedForTenantAsync(db, tenantId, code, ct);

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        if (!perms.Contains($"lc:{code}:{PermissionActions.Import}") && !perms.Contains($"lc:{code}:{PermissionActions.Create}"))
        {
            throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private async Task<(LcPage Page, PageConfig Config)> LoadPublishedSnapshotAsync(string code, CancellationToken ct)
    {
        if (!PageConfigValidator.IsValidCode(code))
        {
            throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Code == code && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var version = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码页面 '{code}' 的已发布快照不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var config = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions)
            ?? throw new BizException($"低代码页面 '{code}' 的已发布快照配置无效");

        return (page, config);
    }

    private static List<FieldConfig> GetEditableHeaderFields(
        PageConfig config,
        IReadOnlyDictionary<string, string> fieldPermissions,
        bool excludeSerial)
        => (config.Header?.Fields ?? [])
            .Where(f => !PageConfigValidator.IsReservedColumnName(f.Code)
                        && !LowCodeRuntimeValidator.IsReadOnlyOrHidden(fieldPermissions, $"header.{f.Code}")
                        && (!excludeSerial || !LowCodeRuntimeValidator.IsSerialField(f)))
            .ToList();

    private static List<FieldConfig> GetEditableDetailFields(
        DetailTableConfig detail,
        IReadOnlyDictionary<string, string> fieldPermissions,
        bool excludeSerial)
        => (detail.Fields ?? [])
            .Where(f => !PageConfigValidator.IsReservedColumnName(f.Code)
                        && !LowCodeRuntimeValidator.IsReadOnlyOrHidden(fieldPermissions, $"details.{detail.Code}.{f.Code}")
                        && (!excludeSerial || !LowCodeRuntimeValidator.IsSerialField(f)))
            .ToList();

    private static ImportFieldOptionDto ToFieldOptionDto(FieldConfig f) => new()
    {
        Code = f.Code,
        Label = f.Label,
        DataType = f.DataType,
        Control = f.Control,
        Required = f.Required,
        Unique = f.Unique,
        IsSerial = LowCodeRuntimeValidator.IsSerialField(f)
    };

    private static async Task<ParsedImportFile> ParseImportFileAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length <= 0)
            throw new BizException("请上传非空的导入文件");

        if (file.Length > MaxFileSizeBytes)
            throw new BizException("导入文件大小不能超过 10MB");

        var ext = Path.GetExtension(file.FileName)?.ToLowerInvariant();
        if (ext is not (".xlsx" or ".csv"))
            throw new BizException("仅支持 .xlsx 或 .csv 格式的导入文件");

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        ms.Position = 0;

        var excelType = ext == ".csv" ? ExcelType.CSV : ExcelType.XLSX;
        List<IDictionary<string, object>> rawRows;
        try
        {
            rawRows = MiniExcel.Query(ms, useHeaderRow: false, excelType: excelType)
                .Cast<IDictionary<string, object>>()
                .ToList();
        }
        catch (Exception ex)
        {
            throw new BizException($"解析导入文件失败: {ex.Message}");
        }

        if (rawRows.Count == 0)
            throw new BizException("导入文件为空，缺少表头行");

        var headerDict = rawRows[0];
        var orderedHeaderKeys = headerDict.Keys
            .OrderBy(ExcelColumnKeyToIndex)
            .ToList();

        var rawHeaders = orderedHeaderKeys
            .Select(k => Convert.ToString(headerDict[k], CultureInfo.InvariantCulture)?.Trim() ?? string.Empty)
            .ToList();

        // 过滤全空尾部列（表头为空且所有数据行对应列均为空）
        var lastActiveColIndex = rawHeaders.FindLastIndex(h => !string.IsNullOrEmpty(h));
        if (lastActiveColIndex < 0)
            throw new BizException("导入文件首行表头不能为空");

        for (var r = 1; r < rawRows.Count; r++)
        {
            var rowDict = rawRows[r];
            for (var c = orderedHeaderKeys.Count - 1; c > lastActiveColIndex; c--)
            {
                if (rowDict.TryGetValue(orderedHeaderKeys[c], out var cellVal) && !IsEmptyCellValue(cellVal))
                {
                    lastActiveColIndex = c;
                    break;
                }
            }
        }

        var activeKeys = orderedHeaderKeys.Take(lastActiveColIndex + 1).ToList();
        var columns = new List<string>(activeKeys.Count);
        var usedColNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < activeKeys.Count; i++)
        {
            var baseName = i < rawHeaders.Count && !string.IsNullOrEmpty(rawHeaders[i])
                ? rawHeaders[i]
                : $"列{i + 1}";

            var finalName = baseName;
            var suffix = 2;
            while (!usedColNames.Add(finalName))
            {
                finalName = $"{baseName}_{suffix++}";
            }
            columns.Add(finalName);
        }

        var parsedRows = new List<ParsedFileRow>();
        for (var r = 1; r < rawRows.Count; r++)
        {
            var rowDict = rawRows[r];
            var cells = new Dictionary<string, object?>(columns.Count, StringComparer.Ordinal);
            var allEmpty = true;

            for (var c = 0; c < columns.Count; c++)
            {
                rowDict.TryGetValue(activeKeys[c], out var cellVal);
                var normalized = NormalizeRawCellValue(cellVal);
                if (!IsEmptyCellValue(normalized))
                {
                    allEmpty = false;
                }
                cells[columns[c]] = normalized;
            }

            if (allEmpty)
                continue;

            if (parsedRows.Count >= MaxImportRows)
                throw new BizException($"单次导入最多支持 {MaxImportRows} 行数据");

            parsedRows.Add(new ParsedFileRow(r + 1, cells));
        }

        return new ParsedImportFile(
            Path.GetFileName(file.FileName),
            columns,
            new HashSet<string>(columns, StringComparer.Ordinal),
            parsedRows);
    }

    private static int ExcelColumnKeyToIndex(string key)
    {
        if (string.IsNullOrEmpty(key))
            return int.MaxValue;

        var index = 0;
        foreach (var ch in key)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                index = index * 26 + (ch - 'A' + 1);
            }
            else if (ch is >= 'a' and <= 'z')
            {
                index = index * 26 + (ch - 'a' + 1);
            }
            else
            {
                return int.MaxValue;
            }
        }
        return index - 1;
    }

    private static object? NormalizeRawCellValue(object? raw)
    {
        if (raw is null or DBNull)
            return null;

        if (raw is string s)
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        return raw;
    }

    private static bool IsEmptyCellValue(object? val) => val switch
    {
        null or DBNull => true,
        string s => string.IsNullOrWhiteSpace(s),
        _ => false
    };

    private static ImportMappingConfigDto BuildSuggestedMapping(
        IReadOnlyList<string> columns,
        IReadOnlyList<ParsedFileRow> rows,
        IReadOnlyList<FieldConfig> headerFields,
        DetailTableConfig? firstDetail,
        IReadOnlyDictionary<string, string> fieldPermissions)
    {
        var normalizedCols = columns
            .Select(c => (Original: c, Normalized: NormalizeColumnName(c)))
            .ToList();

        var claimedCols = new HashSet<string>(StringComparer.Ordinal);
        var headerMapping = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in headerFields)
        {
            var matched = FindMatchingColumn(normalizedCols, claimedCols, field, prefixCode: null, prefixTitle: null);
            if (matched is not null)
            {
                headerMapping[field.Code] = matched;
                claimedCols.Add(matched);
            }
        }

        string? detailCode = null;
        Dictionary<string, string>? detailMapping = null;
        if (firstDetail is not null)
        {
            var detailFields = GetEditableDetailFields(firstDetail, fieldPermissions, excludeSerial: false);
            var matchedDetail = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var field in detailFields)
            {
                var matched = FindMatchingColumn(normalizedCols, claimedCols, field, firstDetail.Code, firstDetail.Title);
                if (matched is not null)
                {
                    matchedDetail[field.Code] = matched;
                    claimedCols.Add(matched);
                }
            }

            if (matchedDetail.Count > 0)
            {
                detailCode = firstDetail.Code;
                detailMapping = matchedDetail;
            }
        }

        string? groupByColumn = null;
        if (detailCode is not null && headerMapping.Count > 0)
        {
            bool AllRowsHaveValue(string colName) =>
                rows.Count == 0 || rows.All(r => r.Cells.TryGetValue(colName, out var v) && !IsEmptyCellValue(v));

            var preferredField =
                headerFields.FirstOrDefault(f => headerMapping.TryGetValue(f.Code, out var col) && f.Unique && f.DataType == "string" && AllRowsHaveValue(col))
                ?? headerFields.FirstOrDefault(f => headerMapping.TryGetValue(f.Code, out var col) && f.Unique && AllRowsHaveValue(col))
                ?? headerFields.FirstOrDefault(f => headerMapping.TryGetValue(f.Code, out var col) && f.Required && f.DataType == "string" && AllRowsHaveValue(col))
                ?? headerFields.FirstOrDefault(f => headerMapping.TryGetValue(f.Code, out var col) && f.DataType == "string" && AllRowsHaveValue(col))
                ?? headerFields.FirstOrDefault(f => headerMapping.TryGetValue(f.Code, out var col) && AllRowsHaveValue(col));

            if (preferredField is not null)
            {
                groupByColumn = headerMapping[preferredField.Code];
            }
        }

        return new ImportMappingConfigDto
        {
            HeaderMapping = headerMapping,
            DetailCode = detailCode,
            DetailMapping = detailMapping,
            GroupByColumn = groupByColumn
        };
    }

    private static string? FindMatchingColumn(
        IReadOnlyList<(string Original, string Normalized)> normalizedCols,
        HashSet<string> claimedCols,
        FieldConfig field,
        string? prefixCode,
        string? prefixTitle)
    {
        var candidates = new List<string>
        {
            NormalizeColumnName(field.Label),
            NormalizeColumnName(field.Code),
            NormalizeColumnName($"{field.Label} ({field.Code})")
        };

        if (!string.IsNullOrWhiteSpace(prefixTitle))
        {
            candidates.Add(NormalizeColumnName($"{prefixTitle}.{field.Label}"));
        }

        if (!string.IsNullOrWhiteSpace(prefixCode))
        {
            candidates.Add(NormalizeColumnName($"{prefixCode}.{field.Code}"));
            candidates.Add(NormalizeColumnName($"{field.Label} ({prefixCode}.{field.Code})"));
        }

        foreach (var candidate in candidates.Where(c => !string.IsNullOrEmpty(c)))
        {
            var match = normalizedCols.FirstOrDefault(col =>
                !claimedCols.Contains(col.Original)
                && string.Equals(col.Normalized, candidate, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(match.Original))
                return match.Original;
        }

        return null;
    }

    private static string NormalizeColumnName(string raw)
        => raw.Trim().Trim('*').Trim();

    private static ImportExecuteOptions ParseExecuteOptions(string? optionsJson)
    {
        if (string.IsNullOrWhiteSpace(optionsJson))
            throw new BizException("导入配置 options 不能为空");

        try
        {
            return JsonSerializer.Deserialize<ImportExecuteOptions>(optionsJson, JsonOptions)
                ?? throw new BizException("导入配置 options 不能为空");
        }
        catch (JsonException ex)
        {
            throw new BizException($"导入配置 options JSON 格式无效: {ex.Message}");
        }
    }

    private static bool IsMasterDataPage(string code, PageConfig config)
        => string.Equals(config.Basic?.Category, "master", StringComparison.OrdinalIgnoreCase)
           || string.Equals(config.Basic?.Category, "quality", StringComparison.OrdinalIgnoreCase)
           || code.StartsWith("md_", StringComparison.OrdinalIgnoreCase)
           || code.StartsWith("qm_", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeImportMode(string? mode, bool isMasterDataPage)
    {
        _ = isMasterDataPage;
        var m = string.IsNullOrWhiteSpace(mode) ? "partial" : mode.Trim().ToLowerInvariant();
        return m switch
        {
            "partial" => "partial",
            "rollback" => "rollback",
            "strict" => "strict",
            _ => throw new BizException($"不支持的导入模式 '{mode}'，仅支持 partial、rollback 或 strict")
        };
    }

    private async Task CreateImportSavepointAsync(string savepointName)
    {
        var dbType = db.CurrentConnectionConfig.DbType;
        var sql = dbType == SqlSugar.DbType.SqlServer
            ? $"SAVE TRANSACTION {savepointName}"
            : $"SAVEPOINT {savepointName}";
        await db.Ado.ExecuteCommandAsync(sql);
    }

    private async Task ReleaseImportSavepointAsync(string savepointName)
    {
        if (db.CurrentConnectionConfig.DbType != SqlSugar.DbType.SqlServer)
        {
            await db.Ado.ExecuteCommandAsync($"RELEASE SAVEPOINT {savepointName}");
        }
    }

    private async Task RollbackToImportSavepointAsync(string savepointName)
    {
        if (db.CurrentConnectionConfig.DbType == SqlSugar.DbType.SqlServer)
        {
            await db.Ado.ExecuteCommandAsync($"ROLLBACK TRANSACTION {savepointName}");
        }
        else
        {
            await db.Ado.ExecuteCommandAsync($"ROLLBACK TO SAVEPOINT {savepointName}");
            await db.Ado.ExecuteCommandAsync($"RELEASE SAVEPOINT {savepointName}");
        }
    }

    private static ValidatedMapping ValidateAndResolveMapping(
        PageConfig config,
        IReadOnlyDictionary<string, string> fieldPermissions,
        IReadOnlyDictionary<string, string>? rawHeaderMapping,
        string? rawDetailCode,
        IReadOnlyDictionary<string, string>? rawDetailMapping,
        string? rawGroupByColumn,
        HashSet<string>? availableExcelColumns)
    {
        var headerFieldsByCode = (config.Header?.Fields ?? [])
            .ToDictionary(f => f.Code, StringComparer.Ordinal);

        var headerMapping = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (fieldCode, excelCol) in rawHeaderMapping ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(excelCol))
                continue;

            var cleanCode = fieldCode.Trim();
            var cleanCol = excelCol.Trim();

            if (PageConfigValidator.IsReservedColumnName(cleanCode))
                throw new BizException($"字段 '{cleanCode}' 为系统保留字段，禁止映射导入");

            if (!headerFieldsByCode.TryGetValue(cleanCode, out var field))
                throw new BizException($"单头目标字段 '{cleanCode}' 不存在于当前页面");

            if (LowCodeRuntimeValidator.IsReadOnlyOrHidden(fieldPermissions, $"header.{field.Code}"))
                throw new BizException($"字段 '{field.Label}' 为只读或隐藏字段，禁止映射导入");

            if (availableExcelColumns is not null && !availableExcelColumns.Contains(cleanCol))
                throw new BizException($"映射的导入列 '{cleanCol}' 在文件中不存在");

            headerMapping[cleanCode] = cleanCol;
        }

        DetailTableConfig? detailConfig = null;
        var detailMapping = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(rawDetailCode))
        {
            var detailCode = rawDetailCode.Trim();
            detailConfig = (config.Details ?? [])
                .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.Ordinal))
                ?? throw new BizException($"明细表 '{detailCode}' 不存在");

            var detailFieldsByCode = (detailConfig.Fields ?? [])
                .ToDictionary(f => f.Code, StringComparer.Ordinal);

            foreach (var (fieldCode, excelCol) in rawDetailMapping ?? new Dictionary<string, string>())
            {
                if (string.IsNullOrWhiteSpace(excelCol))
                    continue;

                var cleanCode = fieldCode.Trim();
                var cleanCol = excelCol.Trim();

                if (PageConfigValidator.IsReservedColumnName(cleanCode))
                    throw new BizException($"明细字段 '{cleanCode}' 为系统保留字段，禁止映射导入");

                if (!detailFieldsByCode.TryGetValue(cleanCode, out var field))
                    throw new BizException($"明细目标字段 '{cleanCode}' 不存在于明细表 '{detailConfig.Title}'");

                if (LowCodeRuntimeValidator.IsReadOnlyOrHidden(fieldPermissions, $"details.{detailConfig.Code}.{field.Code}"))
                    throw new BizException($"明细字段 '{field.Label}' 为只读或隐藏字段，禁止映射导入");

                if (availableExcelColumns is not null && !availableExcelColumns.Contains(cleanCol))
                    throw new BizException($"映射的导入列 '{cleanCol}' 在文件中不存在");

                detailMapping[cleanCode] = cleanCol;
            }
        }

        if (headerMapping.Count == 0 && detailMapping.Count == 0)
            throw new BizException("请至少配置一个可写字段映射");

        string? groupByExcelColumn = null;
        if (!string.IsNullOrWhiteSpace(rawGroupByColumn))
        {
            var candidate = rawGroupByColumn.Trim();
            if (availableExcelColumns is null)
            {
                groupByExcelColumn = candidate;
            }
            else if (availableExcelColumns.Contains(candidate))
            {
                groupByExcelColumn = candidate;
            }
            else if (headerMapping.TryGetValue(candidate, out var mappedCol))
            {
                groupByExcelColumn = mappedCol;
            }
            else
            {
                throw new BizException($"分组列 '{candidate}' 在导入文件中不存在");
            }
        }

        return new ValidatedMapping(headerMapping, detailConfig, detailMapping, groupByExcelColumn);
    }

    private sealed record PreparedPartialRowEntry(
        ParsedFileRow Row,
        Dictionary<string, object?> HeaderValues,
        Dictionary<string, object?> DetailValues);

    private sealed record PreparedPartialGroup(
        string? Key,
        List<PreparedPartialRowEntry> Entries,
        Dictionary<string, object?> FallbackHeaderValues)
    {
        public ImportGroup ToImportGroup() => new(Key, Entries.Select(e => e.Row).ToList());
    }

    private static (List<ImportGroup> Groups, List<ImportRowErrorDto> Errors) BuildImportGroups(
        List<ParsedFileRow> rows,
        ValidatedMapping mapping)
    {
        if (mapping.DetailConfig is null)
        {
            var singleGroups = rows.Select(r => new ImportGroup(null, [r])).ToList();
            return (singleGroups, []);
        }

        // 主从单据未显式指定分组列时，使用默认单一分组（合并有效行组成单据，而非拆成每行一单）
        if (string.IsNullOrWhiteSpace(mapping.GroupByExcelColumn))
        {
            return rows.Count == 0
                ? ([], [])
                : ([new ImportGroup("__default__", [.. rows])], []);
        }

        var groupByCol = mapping.GroupByExcelColumn;
        var groupsByKey = new Dictionary<string, ImportGroup>(StringComparer.Ordinal);
        var orderedGroups = new List<ImportGroup>();
        var errors = new List<ImportRowErrorDto>();

        foreach (var row in rows)
        {
            row.Cells.TryGetValue(groupByCol, out var rawKey);
            var keyStr = rawKey is null ? null : Convert.ToString(rawKey, CultureInfo.InvariantCulture)?.Trim();
            if (string.IsNullOrEmpty(keyStr))
            {
                errors.Add(new ImportRowErrorDto
                {
                    RowNumber = row.RowNumber,
                    Reason = $"分组列 '{groupByCol}' 不能为空",
                    RawRow = row.Cells
                });
                continue;
            }

            if (!groupsByKey.TryGetValue(keyStr, out var grp))
            {
                grp = new ImportGroup(keyStr, []);
                groupsByKey[keyStr] = grp;
                orderedGroups.Add(grp);
            }

            grp.Rows.Add(row);
        }

        return (orderedGroups, errors);
    }

    private static bool TryBuildGroupJsonBody(
        ImportGroup group,
        ValidatedMapping mapping,
        IReadOnlyList<FieldConfig> mappedHeaderFields,
        IReadOnlyList<FieldConfig> mappedDetailFields,
        IReadOnlyDictionary<string, Dictionary<string, string>> dictLabelToValue,
        IReadOnlyDictionary<string, ReverseSourceMap> lookupReverseMaps,
        out JsonElement body,
        out List<ImportRowErrorDto> errors)
    {
        errors = [];
        body = default;

        var firstRow = group.Rows[0];
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        var headerErrors = new List<string>();

        foreach (var field in mappedHeaderFields)
        {
            var excelCol = mapping.HeaderMapping[field.Code];
            firstRow.Cells.TryGetValue(excelCol, out var rawCell);
            if (TryConvertImportCell(rawCell, field, dictLabelToValue, lookupReverseMaps, out var converted, out var errMsg))
            {
                if (converted is not null)
                {
                    payload[field.Code] = converted;
                }
            }
            else
            {
                headerErrors.Add(errMsg!);
            }
        }

        if (headerErrors.Count > 0)
        {
            errors.Add(new ImportRowErrorDto
            {
                RowNumber = firstRow.RowNumber,
                Reason = string.Join("；", headerErrors),
                RawRow = firstRow.Cells
            });
        }

        if (mapping.DetailConfig is not null && mapping.DetailMapping.Count > 0)
        {
            var detailRows = new List<Dictionary<string, object?>>(group.Rows.Count);
            foreach (var row in group.Rows)
            {
                var detailDict = new Dictionary<string, object?>(StringComparer.Ordinal);
                var rowErrs = new List<string>();

                foreach (var field in mappedDetailFields)
                {
                    var excelCol = mapping.DetailMapping[field.Code];
                    row.Cells.TryGetValue(excelCol, out var rawCell);
                    if (TryConvertImportCell(rawCell, field, dictLabelToValue, lookupReverseMaps, out var converted, out var errMsg))
                    {
                        if (converted is not null)
                        {
                            detailDict[field.Code] = converted;
                        }
                    }
                    else
                    {
                        rowErrs.Add(errMsg!);
                    }
                }

                if (rowErrs.Count > 0)
                {
                    errors.Add(new ImportRowErrorDto
                    {
                        RowNumber = row.RowNumber,
                        Reason = string.Join("；", rowErrs),
                        RawRow = row.Cells
                    });
                }
                else
                {
                    detailRows.Add(detailDict);
                }
            }

            payload[mapping.DetailConfig.Code] = detailRows;
        }

        if (errors.Count > 0)
            return false;

        body = JsonSerializer.SerializeToElement(payload, AdminJsonOptions.Default);
        return true;
    }

    private static bool TryPreparePartialGroup(
        ImportGroup group,
        ValidatedMapping mapping,
        IReadOnlyList<FieldConfig> mappedHeaderFields,
        IReadOnlyList<FieldConfig> mappedDetailFields,
        IReadOnlyDictionary<string, Dictionary<string, string>> dictLabelToValue,
        IReadOnlyDictionary<string, ReverseSourceMap> lookupReverseMaps,
        out PreparedPartialGroup? preparedGroup,
        out List<ImportRowErrorDto> rowErrors)
    {
        rowErrors = [];
        var goodEntries = new List<PreparedPartialRowEntry>(group.Rows.Count);
        var fallbackHeaderValues = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var row in group.Rows)
        {
            var rowErrs = new List<string>();
            var rowHeaderVals = new Dictionary<string, object?>(StringComparer.Ordinal);

            foreach (var field in mappedHeaderFields)
            {
                var excelCol = mapping.HeaderMapping[field.Code];
                row.Cells.TryGetValue(excelCol, out var rawCell);
                if (TryConvertImportCell(rawCell, field, dictLabelToValue, lookupReverseMaps, out var converted, out var errMsg))
                {
                    if (converted is not null)
                    {
                        rowHeaderVals[field.Code] = converted;
                        fallbackHeaderValues.TryAdd(field.Code, converted);
                    }
                }
                else
                {
                    rowErrs.Add(errMsg!);
                }
            }

            var detailDict = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (mapping.DetailConfig is not null && mapping.DetailMapping.Count > 0)
            {
                foreach (var field in mappedDetailFields)
                {
                    var excelCol = mapping.DetailMapping[field.Code];
                    row.Cells.TryGetValue(excelCol, out var rawCell);
                    if (TryConvertImportCell(rawCell, field, dictLabelToValue, lookupReverseMaps, out var converted, out var errMsg))
                    {
                        if (converted is not null)
                        {
                            detailDict[field.Code] = converted;
                        }
                    }
                    else
                    {
                        rowErrs.Add(errMsg!);
                    }
                }
            }

            if (rowErrs.Count > 0)
            {
                rowErrors.Add(new ImportRowErrorDto
                {
                    RowNumber = row.RowNumber,
                    Reason = string.Join("；", rowErrs.Distinct(StringComparer.Ordinal)),
                    RawRow = row.Cells
                });
            }
            else
            {
                goodEntries.Add(new PreparedPartialRowEntry(row, rowHeaderVals, detailDict));
            }
        }

        if (goodEntries.Count == 0)
        {
            preparedGroup = null;
            return false;
        }

        preparedGroup = new PreparedPartialGroup(group.GroupKey, goodEntries, fallbackHeaderValues);
        return true;
    }

    private static JsonElement BuildPartialGroupJsonBody(
        PreparedPartialGroup group,
        ValidatedMapping mapping,
        IReadOnlyList<FieldConfig> mappedHeaderFields)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in mappedHeaderFields)
        {
            object? chosen = null;
            foreach (var entry in group.Entries)
            {
                if (entry.HeaderValues.TryGetValue(field.Code, out var v) && v is not null)
                {
                    chosen = v;
                    break;
                }
            }

            if (chosen is null && group.FallbackHeaderValues.TryGetValue(field.Code, out var fallback) && fallback is not null)
            {
                chosen = fallback;
            }

            if (chosen is not null)
            {
                payload[field.Code] = chosen;
            }
        }

        if (mapping.DetailConfig is not null && mapping.DetailMapping.Count > 0)
        {
            payload[mapping.DetailConfig.Code] = group.Entries.Select(e => e.DetailValues).ToList();
        }

        return JsonSerializer.SerializeToElement(payload, AdminJsonOptions.Default);
    }

    private async Task<int> ExecutePartialGroupAsync(
        string code,
        PreparedPartialGroup preparedGroup,
        ValidatedMapping mapping,
        IReadOnlyList<FieldConfig> mappedHeaderFields,
        List<ImportRowErrorDto> rowErrors,
        CancellationToken ct)
    {
        var currentGroup = preparedGroup;
        var body = BuildPartialGroupJsonBody(currentGroup, mapping, mappedHeaderFields);

        try
        {
            await runtimeService.CreateWithOptionsAsync(
                code,
                body,
                new RuntimeCreateOptions
                {
                    ActionName = "导入",
                    UseExistingTransaction = false,
                    SkipPermissionCheck = true
                },
                ct);
            return currentGroup.Entries.Count;
        }
        catch (Exception ex) when (ex is ValidationException or BizException or SqliteException)
        {
            var detailCode = mapping.DetailConfig?.Code;
            if (currentGroup.Entries.Count <= 1 || detailCode is null)
            {
                rowErrors.AddRange(MapCreateExceptionToRowErrors(currentGroup.ToImportGroup(), detailCode, ex));
                return 0;
            }

            // 优先剥离 FluentValidation 精确命中的坏明细行，若无剩余或仅有纯明细错则尝试一次重提
            if (ex is ValidationException vex)
            {
                var (byRowIndex, generalMessages) = ParseValidationErrorsByRowIndex(currentGroup.ToImportGroup(), detailCode, vex);
                if (byRowIndex.Count > 0 && generalMessages.Count == 0)
                {
                    var badIndices = new HashSet<int>(byRowIndex.Keys);
                    foreach (var kv in byRowIndex.OrderBy(kv => kv.Key))
                    {
                        var badRow = currentGroup.Entries[kv.Key].Row;
                        rowErrors.Add(new ImportRowErrorDto
                        {
                            RowNumber = badRow.RowNumber,
                            Reason = string.Join("；", kv.Value.Distinct(StringComparer.Ordinal)),
                            RawRow = badRow.Cells
                        });
                    }

                    var remainingEntries = currentGroup.Entries
                        .Where((_, idx) => !badIndices.Contains(idx))
                        .ToList();
                    if (remainingEntries.Count == 0)
                    {
                        return 0;
                    }

                    currentGroup = new PreparedPartialGroup(currentGroup.Key, remainingEntries, currentGroup.FallbackHeaderValues);
                    var retryBody = BuildPartialGroupJsonBody(currentGroup, mapping, mappedHeaderFields);
                    try
                    {
                        await runtimeService.CreateWithOptionsAsync(
                            code,
                            retryBody,
                            new RuntimeCreateOptions
                            {
                                ActionName = "导入",
                                UseExistingTransaction = false,
                                SkipPermissionCheck = true
                            },
                            ct);
                        return currentGroup.Entries.Count;
                    }
                    catch (Exception retryEx) when (retryEx is ValidationException or BizException or SqliteException)
                    {
                        if (currentGroup.Entries.Count <= 1)
                        {
                            rowErrors.AddRange(MapCreateExceptionToRowErrors(currentGroup.ToImportGroup(), detailCode, retryEx));
                            return 0;
                        }
                    }
                }
            }

            // 若仍有业务异常/数据库异常或通用校验失败，逐行在回滚探针事务中独立验证每行并收集全部坏行错误
            return await ProbeAndSavePartialGroupAsync(
                code,
                currentGroup,
                mapping,
                mappedHeaderFields,
                rowErrors,
                ct);
        }
    }

    private async Task<int> ProbeAndSavePartialGroupAsync(
        string code,
        PreparedPartialGroup group,
        ValidatedMapping mapping,
        IReadOnlyList<FieldConfig> mappedHeaderFields,
        List<ImportRowErrorDto> rowErrors,
        CancellationToken ct)
    {
        var detailCode = mapping.DetailConfig?.Code;
        var survivingEntries = new List<PreparedPartialRowEntry>(group.Entries.Count);
        var probeDiffLogs = new List<DiffLogEntry>();

        await db.Ado.BeginTranAsync();
        try
        {
            for (var idx = 0; idx < group.Entries.Count; idx++)
            {
                var entry = group.Entries[idx];
                var singleGroup = new PreparedPartialGroup(group.Key, [entry], group.FallbackHeaderValues);
                var singleBody = BuildPartialGroupJsonBody(singleGroup, mapping, mappedHeaderFields);
                var savepointName = $"sp_imp_probe_{idx}";
                await CreateImportSavepointAsync(savepointName);
                try
                {
                    await runtimeService.CreateWithOptionsAsync(
                        code,
                        singleBody,
                        new RuntimeCreateOptions
                        {
                            ActionName = "导入",
                            UseExistingTransaction = true,
                            SkipPermissionCheck = true,
                            ExternalDiffLogs = probeDiffLogs
                        },
                        ct);
                    await RollbackToImportSavepointAsync(savepointName);
                    survivingEntries.Add(entry);
                }
                catch (Exception rowEx) when (rowEx is ValidationException or BizException or SqliteException)
                {
                    await RollbackToImportSavepointAsync(savepointName);
                    rowErrors.AddRange(MapCreateExceptionToRowErrors(singleGroup.ToImportGroup(), detailCode, rowEx));
                }
            }
        }
        finally
        {
            if (db.Ado.Transaction is not null)
            {
                await db.Ado.RollbackTranAsync();
            }
        }

        if (survivingEntries.Count == 0)
        {
            return 0;
        }

        var finalGroup = new PreparedPartialGroup(group.Key, survivingEntries, group.FallbackHeaderValues);
        var finalBody = BuildPartialGroupJsonBody(finalGroup, mapping, mappedHeaderFields);
        try
        {
            await runtimeService.CreateWithOptionsAsync(
                code,
                finalBody,
                new RuntimeCreateOptions
                {
                    ActionName = "导入",
                    UseExistingTransaction = false,
                    SkipPermissionCheck = true
                },
                ct);
            return survivingEntries.Count;
        }
        catch (Exception finalEx) when (finalEx is ValidationException or BizException or SqliteException)
        {
            rowErrors.AddRange(MapCreateExceptionToRowErrors(finalGroup.ToImportGroup(), detailCode, finalEx));
            return 0;
        }
    }

    private static bool TryConvertImportCell(
        object? rawCell,
        FieldConfig field,
        IReadOnlyDictionary<string, Dictionary<string, string>> dictLabelToValue,
        IReadOnlyDictionary<string, ReverseSourceMap> lookupReverseMaps,
        out object? converted,
        out string? errorMessage)
    {
        converted = null;
        errorMessage = null;

        if (rawCell is null || IsEmptyCellValue(rawCell))
            return true;

        var cellValue = rawCell;
        var reverseMap = BuildReverseSourceMap(field, dictLabelToValue, lookupReverseMaps);
        var isStrictLookupSource = lookupReverseMaps.ContainsKey(GetLookupSourceCacheKey(field.Source));

        if (field.Control == "multiSelect")
        {
            var rawStr = Convert.ToString(cellValue, CultureInfo.InvariantCulture)?.Trim();
            if (string.IsNullOrEmpty(rawStr))
                return true;

            List<string> tokens;
            if (rawStr.StartsWith('['))
            {
                try
                {
                    tokens = JsonSerializer.Deserialize<List<string>>(rawStr, AdminJsonOptions.Default) ?? [];
                }
                catch (JsonException)
                {
                    errorMessage = $"{field.Label}多选格式无效";
                    return false;
                }
            }
            else
            {
                tokens = rawStr
                    .Split([';', ',', '；', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToList();
            }

            if (reverseMap is not null)
            {
                tokens = tokens
                    .Select(t => ResolveReverseMappedToken(t, reverseMap))
                    .ToList();
            }

            converted = tokens;
            return true;
        }

        if (reverseMap is not null)
        {
            var rawStr = Convert.ToString(cellValue, CultureInfo.InvariantCulture)?.Trim();
            if (string.IsNullOrEmpty(rawStr))
                return true;

            if (TryResolveReverseMappedToken(rawStr, reverseMap, out var resolved))
            {
                cellValue = resolved;
            }
            else if (isStrictLookupSource)
            {
                errorMessage = $"{field.Label} '{rawStr}' 未匹配到有效记录，请检查编码或名称";
                return false;
            }
        }

        switch (field.DataType)
        {
            case "bool":
                return TryConvertBoolCell(cellValue, field.Label, out converted, out errorMessage);

            case "int":
                return TryConvertIntCell(cellValue, field.Label, out converted, out errorMessage);

            case "decimal":
                return TryConvertDecimalCell(cellValue, field.Label, out converted, out errorMessage);

            case "date":
                return TryConvertDateCell(cellValue, field.Label, includeTime: false, out converted, out errorMessage);

            case "datetime":
                return TryConvertDateCell(cellValue, field.Label, includeTime: true, out converted, out errorMessage);

            default:
                if (cellValue is DateTime dt)
                {
                    converted = dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                }
                else
                {
                    converted = Convert.ToString(cellValue, CultureInfo.InvariantCulture);
                }
                return true;
        }
    }

    private sealed record ReverseSourceMap(
        HashSet<string> ValidValues,
        Dictionary<string, string> ValuesIgnoreCase,
        Dictionary<string, string> LabelToValueExact,
        Dictionary<string, string> LabelToValueIgnoreCase);

    private static ReverseSourceMap? BuildReverseSourceMap(
        FieldConfig field,
        IReadOnlyDictionary<string, Dictionary<string, string>> dictLabelToValue,
        IReadOnlyDictionary<string, ReverseSourceMap> lookupReverseMaps)
    {
        var sourceType = ResolveSourceType(field.Source);
        if (sourceType == "dict" && !string.IsNullOrWhiteSpace(field.Source?.DictCode))
        {
            if (!dictLabelToValue.TryGetValue(field.Source.DictCode.Trim(), out var entries))
                return null;

            return CreateReverseSourceMap(entries.Select(kv => (Value: kv.Key, Label: kv.Value)));
        }

        if (sourceType == "options" && field.Source?.Options is { Count: > 0 })
        {
            var pairs = new List<(string Value, string Label)>();
            foreach (var opt in field.Source.Options)
            {
                var valStr = ExtractJsonScalarAsString(opt.Value);
                if (valStr is not null)
                {
                    pairs.Add((valStr, opt.Label));
                }
            }
            return CreateReverseSourceMap(pairs);
        }

        if (sourceType is "page" or "entity")
        {
            var cacheKey = GetLookupSourceCacheKey(field.Source);
            if (lookupReverseMaps.TryGetValue(cacheKey, out var lookupMap))
                return lookupMap;
        }

        return null;
    }

    private static string GetLookupSourceCacheKey(DataSourceRef? source)
    {
        if (source is null) return string.Empty;
        var type = ResolveSourceType(source);
        return type switch
        {
            "page" => $"page:{source.PageCode?.Trim()}:{source.ValueField?.Trim()}:{source.LabelField?.Trim()}",
            "entity" => $"entity:{source.Entity?.Trim()}:{source.ValueField?.Trim()}:{source.LabelField?.Trim()}",
            _ => string.Empty
        };
    }

    private static bool TryResolveReverseMappedToken(string raw, ReverseSourceMap map, out string resolved)
    {
        if (map.ValidValues.Contains(raw))
        {
            resolved = raw;
            return true;
        }

        if (map.ValuesIgnoreCase.TryGetValue(raw, out var canonicalVal))
        {
            resolved = canonicalVal;
            return true;
        }

        if (map.LabelToValueExact.TryGetValue(raw, out var mappedExact))
        {
            resolved = mappedExact;
            return true;
        }

        if (map.LabelToValueIgnoreCase.TryGetValue(raw, out var mappedIgnoreCase))
        {
            resolved = mappedIgnoreCase;
            return true;
        }

        resolved = raw;
        return false;
    }

    private static string ResolveReverseMappedToken(string raw, ReverseSourceMap map)
        => TryResolveReverseMappedToken(raw, map, out var resolved) ? resolved : raw;

    private static ReverseSourceMap CreateReverseSourceMap(IEnumerable<(string Value, string Label)> pairs)
    {
        var validValues = new HashSet<string>(StringComparer.Ordinal);
        var valuesIgnoreCase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var labelExact = new Dictionary<string, string>(StringComparer.Ordinal);
        var labelIgnoreCase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (val, label) in pairs)
        {
            validValues.Add(val);
            valuesIgnoreCase.TryAdd(val, val);
            if (!string.IsNullOrEmpty(label))
            {
                labelExact.TryAdd(label, val);
                labelIgnoreCase.TryAdd(label, val);
            }
        }

        return new ReverseSourceMap(validValues, valuesIgnoreCase, labelExact, labelIgnoreCase);
    }

    private static bool TryConvertBoolCell(object rawCell, string label, out object? converted, out string? errorMessage)
    {
        converted = null;
        errorMessage = null;

        switch (rawCell)
        {
            case bool b:
                converted = b;
                return true;
            case int i when i is 0 or 1:
                converted = i == 1;
                return true;
            case long l when l is 0 or 1:
                converted = l == 1;
                return true;
            case double d when d is 0d or 1d:
                converted = Math.Abs(d - 1d) < double.Epsilon;
                return true;
            case decimal m when m is 0m or 1m:
                converted = m == 1m;
                return true;
            default:
                var s = Convert.ToString(rawCell, CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(s))
                    return true;

                if (s is "是" or "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)
                    || s.Equals("yes", StringComparison.OrdinalIgnoreCase) || s.Equals("y", StringComparison.OrdinalIgnoreCase))
                {
                    converted = true;
                    return true;
                }

                if (s is "否" or "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)
                    || s.Equals("no", StringComparison.OrdinalIgnoreCase) || s.Equals("n", StringComparison.OrdinalIgnoreCase))
                {
                    converted = false;
                    return true;
                }

                errorMessage = $"{label}必须是有效布尔值";
                return false;
        }
    }

    private static bool TryConvertIntCell(object rawCell, string label, out object? converted, out string? errorMessage)
    {
        converted = null;
        errorMessage = null;

        switch (rawCell)
        {
            case int i:
                converted = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                converted = (int)l;
                return true;
            case double d when !double.IsNaN(d) && !double.IsInfinity(d)
                               && Math.Truncate(d) == d && d >= int.MinValue && d <= int.MaxValue:
                converted = (int)d;
                return true;
            case decimal m when Math.Truncate(m) == m && m >= int.MinValue && m <= int.MaxValue:
                converted = (int)m;
                return true;
            default:
                var s = Convert.ToString(rawCell, CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(s))
                    return true;

                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    converted = parsed;
                    return true;
                }

                errorMessage = $"{label}必须是有效整数";
                return false;
        }
    }

    private static bool TryConvertDecimalCell(object rawCell, string label, out object? converted, out string? errorMessage)
    {
        converted = null;
        errorMessage = null;

        switch (rawCell)
        {
            case decimal m:
                converted = m;
                return true;
            case int i:
                converted = (decimal)i;
                return true;
            case long l:
                converted = (decimal)l;
                return true;
            case double d when !double.IsNaN(d) && !double.IsInfinity(d):
                converted = Convert.ToDecimal(d, CultureInfo.InvariantCulture);
                return true;
            default:
                var s = Convert.ToString(rawCell, CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(s))
                    return true;

                if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                {
                    converted = parsed;
                    return true;
                }

                errorMessage = $"{label}必须是有效数字";
                return false;
        }
    }

    private static bool TryConvertDateCell(
        object rawCell,
        string label,
        bool includeTime,
        out object? converted,
        out string? errorMessage)
    {
        converted = null;
        errorMessage = null;
        var format = includeTime ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd";

        if (rawCell is DateTime dt)
        {
            converted = dt.ToString(format, CultureInfo.InvariantCulture);
            return true;
        }

        if (rawCell is DateOnly dateOnly)
        {
            converted = dateOnly.ToDateTime(TimeOnly.MinValue).ToString(format, CultureInfo.InvariantCulture);
            return true;
        }

        if (rawCell is double or float or int or long or decimal)
        {
            var oa = Convert.ToDouble(rawCell, CultureInfo.InvariantCulture);
            if (oa > -657435d && oa < 2958466d)
            {
                converted = DateTime.FromOADate(oa).ToString(format, CultureInfo.InvariantCulture);
                return true;
            }
        }

        var s = Convert.ToString(rawCell, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(s))
            return true;

        if (!includeTime && DateOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dOnly))
        {
            converted = dOnly.ToString(format, CultureInfo.InvariantCulture);
            return true;
        }

        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            converted = parsed.ToString(format, CultureInfo.InvariantCulture);
            return true;
        }

        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var numOa)
            && numOa is > 1d and < 2958466d)
        {
            converted = DateTime.FromOADate(numOa).ToString(format, CultureInfo.InvariantCulture);
            return true;
        }

        errorMessage = includeTime ? $"{label}必须是有效日期时间" : $"{label}必须是有效日期";
        return false;
    }

    private static (Dictionary<int, List<string>> ByRowIndex, List<string> GeneralMessages) ParseValidationErrorsByRowIndex(
        ImportGroup group,
        string? detailCode,
        ValidationException vex)
    {
        var byRowIndex = new Dictionary<int, List<string>>();
        var generalMessages = new List<string>();
        Regex? detailIndexRegex = string.IsNullOrEmpty(detailCode)
            ? null
            : new Regex($"^(?:details\\.)?{Regex.Escape(detailCode)}\\[(\\d+)\\](?:\\.|$)", RegexOptions.Compiled);

        foreach (var failure in vex.Errors)
        {
            if (detailIndexRegex is not null && !string.IsNullOrEmpty(failure.PropertyName))
            {
                var match = detailIndexRegex.Match(failure.PropertyName);
                if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
                    && idx >= 0 && idx < group.Rows.Count)
                {
                    if (!byRowIndex.TryGetValue(idx, out var list))
                    {
                        list = [];
                        byRowIndex[idx] = list;
                    }
                    list.Add(failure.ErrorMessage);
                    continue;
                }
            }

            generalMessages.Add(failure.ErrorMessage);
        }

        return (byRowIndex, generalMessages);
    }

    private static List<ImportRowErrorDto> MapCreateExceptionToRowErrors(
        ImportGroup group,
        string? detailCode,
        Exception ex)
    {
        if (ex is ValidationException vex)
        {
            var (byRowIndex, generalMessages) = ParseValidationErrorsByRowIndex(group, detailCode, vex);

            if (byRowIndex.Count > 0 && generalMessages.Count == 0)
            {
                return byRowIndex
                    .OrderBy(kv => kv.Key)
                    .Select(kv => new ImportRowErrorDto
                    {
                        RowNumber = group.Rows[kv.Key].RowNumber,
                        Reason = string.Join("；", kv.Value.Distinct(StringComparer.Ordinal)),
                        RawRow = group.Rows[kv.Key].Cells
                    })
                    .ToList();
            }

            var results = new List<ImportRowErrorDto>();
            var row0Messages = new List<string>(generalMessages);
            if (byRowIndex.TryGetValue(0, out var row0DetailErrs))
            {
                row0Messages.AddRange(row0DetailErrs);
            }

            var row0Reason = string.Join("；", row0Messages.Distinct(StringComparer.Ordinal));
            results.Add(new ImportRowErrorDto
            {
                RowNumber = group.Rows[0].RowNumber,
                Reason = string.IsNullOrWhiteSpace(row0Reason) ? "数据校验失败" : row0Reason,
                RawRow = group.Rows[0].Cells
            });

            foreach (var kv in byRowIndex.Where(kv => kv.Key > 0).OrderBy(kv => kv.Key))
            {
                results.Add(new ImportRowErrorDto
                {
                    RowNumber = group.Rows[kv.Key].RowNumber,
                    Reason = string.Join("；", kv.Value.Distinct(StringComparer.Ordinal)),
                    RawRow = group.Rows[kv.Key].Cells
                });
            }

            return results;
        }

        var message = ex switch
        {
            BizException biz => biz.Message,
            SqliteException sqlEx when sqlEx.SqliteErrorCode == 19 => "数据违反唯一性或非空约束，保存失败",
            _ => ex.Message
        };

        return
        [
            new ImportRowErrorDto
            {
                RowNumber = group.Rows[0].RowNumber,
                Reason = message,
                RawRow = group.Rows[0].Cells
            }
        ];
    }

    private async Task<Dictionary<string, Dictionary<string, string>>> LoadDictReverseMapsAsync(
        IReadOnlyList<FieldConfig> fields,
        long tenantId,
        CancellationToken ct)
    {
        var dictCodes = fields
            .Where(f => string.Equals(ResolveSourceType(f.Source), "dict", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(f.Source?.DictCode))
            .Select(f => f.Source!.DictCode!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (dictCodes.Count == 0)
            return result;

        var types = await db.Queryable<SysDictType>()
            .Where(t => t.TenantId == tenantId && dictCodes.Contains(t.Code) && t.Status == 1)
            .ToListAsync(ct);

        if (types.Count == 0)
            return result;

        var typeIds = types.Select(t => t.Id).ToList();
        var items = await db.Queryable<SysDictData>()
            .Where(d => d.TenantId == tenantId && typeIds.Contains(d.DictTypeId) && d.Status == 1)
            .OrderBy(d => d.Sort)
            .ToListAsync(ct);

        var itemsByType = items.GroupBy(d => d.DictTypeId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var dictType in types)
        {
            var valueToLabel = new Dictionary<string, string>(StringComparer.Ordinal);
            if (itemsByType.TryGetValue(dictType.Id, out var dictItems))
            {
                foreach (var item in dictItems)
                {
                    valueToLabel.TryAdd(item.Value, item.Label);
                }
            }
            result[dictType.Code] = valueToLabel;
        }

        return result;
    }

    private async Task<Dictionary<string, ReverseSourceMap>> LoadLookupReverseMapsAsync(
        IReadOnlyList<FieldConfig> fields,
        CancellationToken ct)
    {
        var result = new Dictionary<string, ReverseSourceMap>(StringComparer.Ordinal);
        if (optionsService is null)
            return result;

        foreach (var field in fields)
        {
            var sourceType = ResolveSourceType(field.Source);
            if (sourceType is not ("page" or "entity") || field.Source is null)
                continue;

            var cacheKey = GetLookupSourceCacheKey(field.Source);
            if (string.IsNullOrEmpty(cacheKey) || result.ContainsKey(cacheKey))
                continue;

            var sanitizedSource = new DataSourceRef
            {
                Type = sourceType,
                PageCode = field.Source.PageCode,
                Entity = field.Source.Entity,
                ValueField = field.Source.ValueField,
                LabelField = field.Source.LabelField
            };

            try
            {
                var resp = await optionsService.QueryOptionsAsync(
                    new RuntimeOptionsQueryRequest
                    {
                        Source = sanitizedSource,
                        Page = 1,
                        PageSize = 2000
                    },
                    ct);

                var pairs = new List<(string Value, string Label)>();
                foreach (var item in resp.Items)
                {
                    var val = Convert.ToString(item.Value, CultureInfo.InvariantCulture)?.Trim();
                    if (string.IsNullOrEmpty(val))
                        continue;

                    // 优先建立编码 -> ID 映射
                    if (item.Raw is not null && item.Raw.TryGetValue("code", out var rawCode))
                    {
                        var codeStr = Convert.ToString(rawCode, CultureInfo.InvariantCulture)?.Trim();
                        if (!string.IsNullOrEmpty(codeStr))
                            pairs.Add((val, codeStr));
                    }

                    if (!string.IsNullOrWhiteSpace(item.Label))
                    {
                        pairs.Add((val, item.Label.Trim()));
                    }

                    if (item.Raw is not null && item.Raw.TryGetValue("name", out var rawName))
                    {
                        var nameStr = Convert.ToString(rawName, CultureInfo.InvariantCulture)?.Trim();
                        if (!string.IsNullOrEmpty(nameStr))
                            pairs.Add((val, nameStr));
                    }
                }

                result[cacheKey] = CreateReverseSourceMap(pairs);
            }
            catch (BizException)
            {
                // 忽略尚未发布或权限受限的外部参照源，交由常规提交校验
            }
        }

        return result;
    }

    private async Task UpsertMappingByNameAsync(
        long tenantId,
        long userId,
        LcPage page,
        string name,
        string mappingJson,
        CancellationToken ct)
    {
        var existing = await db.Queryable<LcImportMapping>()
            .Where(m => m.TenantId == tenantId && m.PageId == page.Id && m.Name == name)
            .FirstAsync(ct);

        if (existing is null)
        {
            var entity = new LcImportMapping
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageId = page.Id,
                PageCode = page.Code,
                Name = name,
                MappingJson = mappingJson,
                IsDefault = false,
                CreatedByUserId = userId
            };
            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        }
        else
        {
            existing.MappingJson = mappingJson;
            await db.Updateable(existing)
                .UpdateColumns(m => new { m.MappingJson, m.UpdatedAt, m.UpdatedBy })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        }
    }

    private static ImportMappingConfigDto ResolveAndValidateSaveMappingRequest(
        PageConfig config,
        IReadOnlyDictionary<string, string> fieldPermissions,
        SaveImportMappingRequest request)
    {
        ImportMappingConfigDto? parsed = null;
        if (request.HeaderMapping is not null || request.DetailMapping is not null || !string.IsNullOrWhiteSpace(request.DetailCode))
        {
            parsed = new ImportMappingConfigDto
            {
                HeaderMapping = request.HeaderMapping ?? new Dictionary<string, string>(StringComparer.Ordinal),
                DetailCode = request.DetailCode,
                DetailMapping = request.DetailMapping,
                GroupByColumn = request.GroupByColumn
            };
        }
        else if (!string.IsNullOrWhiteSpace(request.MappingJson))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<ImportMappingConfigDto>(request.MappingJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new BizException($"映射配置 JSON 格式无效: {ex.Message}");
            }
        }

        if (parsed is null)
            throw new BizException("映射配置不能为空");

        var validated = ValidateAndResolveMapping(
            config,
            fieldPermissions,
            parsed.HeaderMapping,
            parsed.DetailCode,
            parsed.DetailMapping,
            parsed.GroupByColumn,
            availableExcelColumns: null);

        return new ImportMappingConfigDto
        {
            HeaderMapping = validated.HeaderMapping,
            DetailCode = validated.DetailConfig?.Code,
            DetailMapping = validated.DetailMapping.Count > 0 ? validated.DetailMapping : null,
            GroupByColumn = validated.GroupByExcelColumn
        };
    }

    private async Task ClearDefaultMappingAsync(
        long tenantId,
        long pageId,
        long userId,
        long? excludeId,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var update = db.Updateable<LcImportMapping>()
            .SetColumns(m => new LcImportMapping
            {
                IsDefault = false,
                UpdatedAt = now,
                UpdatedBy = userId
            })
            .Where(m => m.TenantId == tenantId && m.PageId == pageId && m.IsDefault);

        if (excludeId.HasValue)
        {
            update = update.Where(m => m.Id != excludeId.Value);
        }

        await update.ExecuteCommandAsync(ct);
    }

    private async Task<string> LoadOperatorNameAsync(long userId, CancellationToken ct)
    {
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .Select(u => new { u.Name })
                .FirstAsync(ct);

            return user?.Name ?? currentUser.Account ?? string.Empty;
        }
    }

    private static ImportMappingDto ToMappingDto(LcImportMapping entity)
    {
        ImportMappingConfigDto? cfg = null;
        if (!string.IsNullOrWhiteSpace(entity.MappingJson))
        {
            try
            {
                cfg = JsonSerializer.Deserialize<ImportMappingConfigDto>(entity.MappingJson, JsonOptions);
            }
            catch (JsonException)
            {
                cfg = null;
            }
        }

        return new ImportMappingDto
        {
            Id = entity.Id,
            PageId = entity.PageId,
            PageCode = entity.PageCode,
            Name = entity.Name,
            HeaderMapping = cfg?.HeaderMapping ?? new Dictionary<string, string>(StringComparer.Ordinal),
            DetailCode = cfg?.DetailCode,
            DetailMapping = cfg?.DetailMapping ?? new Dictionary<string, string>(StringComparer.Ordinal),
            GroupByColumn = cfg?.GroupByColumn,
            MappingJson = entity.MappingJson,
            IsDefault = entity.IsDefault,
            CreatedByUserId = entity.CreatedByUserId,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };
    }

    private static ImportLogListItemDto ToLogListItemDto(LcImportLog log) => new()
    {
        Id = log.Id,
        PageId = log.PageId,
        PageCode = log.PageCode,
        FileName = log.FileName,
        MappingName = log.MappingName,
        Mode = log.Mode,
        TotalRows = log.TotalRows,
        SuccessRows = log.SuccessRows,
        FailedRows = log.FailedRows,
        Status = log.Status,
        OperatorId = log.OperatorId,
        OperatorAccount = log.OperatorAccount,
        OperatorName = log.OperatorName,
        CreatedAt = log.CreatedAt
    };

    private static ImportLogDetailDto ToLogDetailDto(LcImportLog log) => new()
    {
        Id = log.Id,
        PageId = log.PageId,
        PageCode = log.PageCode,
        FileName = log.FileName,
        MappingName = log.MappingName,
        Mode = log.Mode,
        TotalRows = log.TotalRows,
        SuccessRows = log.SuccessRows,
        FailedRows = log.FailedRows,
        Status = log.Status,
        ErrorsJson = log.ErrorsJson,
        Errors = DeserializeErrors(log.ErrorsJson),
        OperatorId = log.OperatorId,
        OperatorAccount = log.OperatorAccount,
        OperatorName = log.OperatorName,
        CreatedAt = log.CreatedAt
    };

    private static List<ImportRowErrorDto> DeserializeErrors(string? errorsJson)
    {
        if (string.IsNullOrWhiteSpace(errorsJson))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<ImportRowErrorDto>>(errorsJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? ResolveSourceType(DataSourceRef? source)
    {
        if (source is null)
            return null;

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
}
