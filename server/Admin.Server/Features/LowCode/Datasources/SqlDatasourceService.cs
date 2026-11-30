using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Datasources;

/// <summary>
/// SQL 数据源管理与试运行服务接口。
/// </summary>
public interface ISqlDatasourceService
{
    Task<PagedResult<SqlDatasourceDto>> GetPageAsync(SqlDatasourcePageQuery query, CancellationToken ct = default);
    Task<List<SqlDatasourceDto>> GetAllAsync(CancellationToken ct = default);
    Task<SqlDatasourceDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<SqlDatasourceDto> CreateAsync(SaveSqlDatasourceRequest request, CancellationToken ct = default);
    Task<SqlDatasourceDto> UpdateAsync(long id, SaveSqlDatasourceRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task<SqlDatasourceTestResult> TestAdhocAsync(TestSqlDatasourceRequest request, CancellationToken ct = default);
    Task<SqlDatasourceTestResult> TestByIdAsync(long id, TestSavedSqlDatasourceRequest? request, CancellationToken ct = default);
}

/// <summary>
/// SQL 数据源管理与试运行服务实现。
/// </summary>
public sealed class SqlDatasourceService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider,
    ISqlDatasourceExecutor executor) : ISqlDatasourceService
{
    public async Task<PagedResult<SqlDatasourceDto>> GetPageAsync(
        SqlDatasourcePageQuery query,
        CancellationToken ct = default)
    {
        await EnsureReadPermissionAsync(ct);

        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<LcDatasource>()
            .WhereIF(!string.IsNullOrEmpty(keyword), x => x.Code.Contains(keyword!) || x.Name.Contains(keyword!))
            .OrderByDescending(x => x.UpdatedAt)
            .OrderByDescending(x => x.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<SqlDatasourceDto>
        {
            Items = rows.Select(ToDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<SqlDatasourceDto>> GetAllAsync(CancellationToken ct = default)
    {
        await EnsureReadPermissionAsync(ct);

        var rows = await db.Queryable<LcDatasource>()
            .OrderBy(x => x.Code)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        return rows.Select(ToDto).ToList();
    }

    public async Task<SqlDatasourceDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await EnsureReadPermissionAsync(ct);

        var entity = await db.Queryable<LcDatasource>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("SQL 数据源不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToDto(entity);
    }

    public async Task<SqlDatasourceDto> CreateAsync(SaveSqlDatasourceRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var code = request.Code.Trim();
        var declaredParams = SqlDatasourceValidator.NormalizeAndValidateParams(request.Params);
        SqlDatasourceValidator.ValidateSql(request.SqlText, declaredParams);

        var exists = await db.Queryable<LcDatasource>()
            .AnyAsync(x => x.Code == code, ct);
        if (exists)
        {
            throw new BizException($"数据源编码 '{code}' 已存在");
        }

        var entity = new LcDatasource
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = code,
            Name = request.Name.Trim(),
            SqlText = request.SqlText.Trim(),
            ParamsJson = JsonSerializer.Serialize(declaredParams, AdminJsonOptions.Default),
            ValueField = request.ValueField.Trim(),
            LabelField = request.LabelField.Trim(),
            MaxRows = Math.Clamp(request.MaxRows, 1, 200),
            Description = request.Description?.Trim()
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity);
    }

    public async Task<SqlDatasourceDto> UpdateAsync(long id, SaveSqlDatasourceRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var entity = await db.Queryable<LcDatasource>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("SQL 数据源不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var code = request.Code.Trim();
        var declaredParams = SqlDatasourceValidator.NormalizeAndValidateParams(request.Params);
        SqlDatasourceValidator.ValidateSql(request.SqlText, declaredParams);

        var codeConflict = await db.Queryable<LcDatasource>()
            .AnyAsync(x => x.Code == code && x.Id != id, ct);
        if (codeConflict)
        {
            throw new BizException($"数据源编码 '{code}' 已存在");
        }

        entity.Code = code;
        entity.Name = request.Name.Trim();
        entity.SqlText = request.SqlText.Trim();
        entity.ParamsJson = JsonSerializer.Serialize(declaredParams, AdminJsonOptions.Default);
        entity.ValueField = request.ValueField.Trim();
        entity.LabelField = request.LabelField.Trim();
        entity.MaxRows = Math.Clamp(request.MaxRows, 1, 200);
        entity.Description = request.Description?.Trim();

        await db.Updateable(entity)
            .UpdateColumns(x => new
            {
                x.Code,
                x.Name,
                x.SqlText,
                x.ParamsJson,
                x.ValueField,
                x.LabelField,
                x.MaxRows,
                x.Description,
                x.UpdatedAt,
                x.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(entity);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<LcDatasource>()
            .AnyAsync(x => x.Id == id, ct);
        if (!exists)
        {
            throw new BizException("SQL 数据源不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        await db.SoftDeleteByIdAsync<LcDatasource>(id, currentUser.UserId);
    }

    public async Task<SqlDatasourceTestResult> TestAdhocAsync(
        TestSqlDatasourceRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var declaredParams = SqlDatasourceValidator.NormalizeAndValidateParams(request.Params);
        SqlDatasourceValidator.ValidateSql(request.SqlText, declaredParams);

        if (!SqlDatasourceValidator.IsValidIdentifier(request.ValueField)
            || !SqlDatasourceValidator.IsValidIdentifier(request.LabelField))
        {
            throw new BizException("valueField 或 labelField 格式无效");
        }

        var customParams = ExtractAndValidateCustomParams(request.ParamValues, declaredParams);

        var tempDs = new LcDatasource
        {
            Code = "adhoc_test",
            Name = "临时测试",
            SqlText = request.SqlText.Trim(),
            ParamsJson = JsonSerializer.Serialize(declaredParams, AdminJsonOptions.Default),
            ValueField = request.ValueField.Trim(),
            LabelField = request.LabelField.Trim(),
            MaxRows = Math.Clamp(request.MaxRows, 1, 200)
        };

        return await executor.ExecuteAsync(tempDs, customParams, request.Keyword, request.Page, request.PageSize, ct: ct);
    }

    public async Task<SqlDatasourceTestResult> TestByIdAsync(
        long id,
        TestSavedSqlDatasourceRequest? request,
        CancellationToken ct = default)
    {
        var entity = await db.Queryable<LcDatasource>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("SQL 数据源不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var declaredParams = SqlDatasourceExecutor.ParseDeclaredParams(entity.ParamsJson);
        var customParams = ExtractAndValidateCustomParams(request?.Params, declaredParams);

        return await executor.ExecuteAsync(
            entity,
            customParams,
            request?.Keyword,
            request?.Page ?? 1,
            request?.PageSize ?? 20,
            ct: ct);
    }

    private async Task EnsureReadPermissionAsync(CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return;

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var perms = await permissionProvider.GetPermissionsAsync(currentUser.UserId.Value, tenantId, ct);
        if (!perms.Contains("lowcode:datasource:select") && !perms.Contains("lowcode:page:select"))
        {
            throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private static Dictionary<string, object?> ExtractAndValidateCustomParams(
        IReadOnlyDictionary<string, JsonElement>? rawParams,
        IReadOnlyList<string> declaredParams)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (rawParams is null)
            return result;

        var declaredSet = new HashSet<string>(declaredParams, StringComparer.Ordinal);
        foreach (var (key, val) in rawParams)
        {
            if (SqlDatasourceValidator.IsSystemParameter(key))
                throw new BizException($"不允许传入系统保留参数 '{key}'");

            if (!declaredSet.Contains(key))
                throw new BizException($"参数 '{key}' 未在数据源中声明");

            result[key] = SqlDatasourceExecutor.ExtractScalarParamValue(key, val);
        }

        return result;
    }

    private static SqlDatasourceDto ToDto(LcDatasource entity) => new()
    {
        Id = entity.Id,
        Code = entity.Code,
        Name = entity.Name,
        SqlText = entity.SqlText,
        Params = [.. SqlDatasourceExecutor.ParseDeclaredParams(entity.ParamsJson)],
        ValueField = entity.ValueField,
        LabelField = entity.LabelField,
        MaxRows = entity.MaxRows,
        Description = entity.Description,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };
}
