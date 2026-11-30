using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Datasources;

/// <summary>
/// 低代码平台级 SQL 数据源管理控制器（路由前缀 <c>/api/v1/lc/datasources</c>）。
/// 列表与详情允许具备页面配置查看权限的编辑员读取选用；增改删及试运行仅限平台超级管理员。
/// </summary>
[ApiController]
[Route("api/v1/lc/datasources")]
public sealed class LowCodeDatasourcesController(ISqlDatasourceService datasourceService) : ControllerBase
{
    /// <summary>分页查询 SQL 数据源列表。</summary>
    [HttpGet]
    public async Task<ApiResult<PagedResult<SqlDatasourceDto>>> GetPage(
        [FromQuery] SqlDatasourcePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await datasourceService.GetPageAsync(query, ct));

    /// <summary>获取全部 SQL 数据源（供设计器下拉选择）。</summary>
    [HttpGet("all")]
    public async Task<ApiResult<List<SqlDatasourceDto>>> GetAll(CancellationToken ct)
        => ApiResult.Ok(await datasourceService.GetAllAsync(ct));

    /// <summary>根据 ID 获取 SQL 数据源详情。</summary>
    [HttpGet("{id:long}")]
    public async Task<ApiResult<SqlDatasourceDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await datasourceService.GetByIdAsync(id, ct));

    /// <summary>新建平台级 SQL 数据源。</summary>
    [HttpPost]
    [SuperAdminOnly]
    [Permission("lowcode:datasource:create")]
    [OpLog("新增SQL数据源", "低代码数据源")]
    public async Task<ApiResult<SqlDatasourceDto>> Create(
        [FromBody] SaveSqlDatasourceRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await datasourceService.CreateAsync(request, ct));

    /// <summary>更新平台级 SQL 数据源。</summary>
    [HttpPut("{id:long}")]
    [SuperAdminOnly]
    [Permission("lowcode:datasource:update")]
    [OpLog("编辑SQL数据源", "低代码数据源")]
    public async Task<ApiResult<SqlDatasourceDto>> Update(
        long id,
        [FromBody] SaveSqlDatasourceRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await datasourceService.UpdateAsync(id, request, ct));

    /// <summary>软删除平台级 SQL 数据源。</summary>
    [HttpDelete("{id:long}")]
    [SuperAdminOnly]
    [Permission("lowcode:datasource:delete")]
    [OpLog("删除SQL数据源", "低代码数据源")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await datasourceService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }

    /// <summary>试运行未保存的 SQL 数据源。</summary>
    [HttpPost("test")]
    [SuperAdminOnly]
    [Permission("lowcode:datasource:update")]
    [OpLog("试运行SQL数据源", "低代码数据源")]
    public async Task<ApiResult<SqlDatasourceTestResult>> TestAdhoc(
        [FromBody] TestSqlDatasourceRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await datasourceService.TestAdhocAsync(request, ct));

    /// <summary>试运行已保存的 SQL 数据源。</summary>
    [HttpPost("{id:long}/test")]
    [SuperAdminOnly]
    [Permission("lowcode:datasource:update")]
    [OpLog("测试已保存SQL数据源", "低代码数据源")]
    public async Task<ApiResult<SqlDatasourceTestResult>> TestById(
        long id,
        [FromBody] TestSavedSqlDatasourceRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await datasourceService.TestByIdAsync(id, request, ct));
}
