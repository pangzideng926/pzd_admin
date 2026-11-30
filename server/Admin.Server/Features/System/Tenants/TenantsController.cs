using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Tenants;

[ApiController]
[Route("api/v1/tenants")]
[SuperAdminOnly]
public sealed class TenantsController(ITenantService tenantService) : ControllerBase
{
    [HttpGet]
    [Permission("system:tenant:select")]
    public async Task<ApiResult<PagedResult<TenantDto>>> GetPaged(
        [FromQuery] TenantQuery query,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await tenantService.GetPagedAsync(query, cancellationToken));

    [HttpGet("all")]
    [Permission("system:tenant:select")]
    public async Task<ApiResult<IReadOnlyList<TenantDto>>> GetAll(CancellationToken cancellationToken)
        => ApiResult.Ok(await tenantService.GetAllAsync(cancellationToken));

    [HttpGet("{id:long}")]
    [Permission("system:tenant:select")]
    public async Task<ApiResult<TenantDto>> GetById(long id, CancellationToken cancellationToken)
        => ApiResult.Ok(await tenantService.GetByIdAsync(id, cancellationToken));

    [HttpPost]
    [Permission("system:tenant:create")]
    [OpLog("新增租户", "租户管理")]
    public async Task<ApiResult<TenantDto>> Create(
        [FromBody] TenantSaveRequest request,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await tenantService.CreateAsync(request, cancellationToken));

    [HttpPut("{id:long}")]
    [Permission("system:tenant:update")]
    [OpLog("修改租户", "租户管理")]
    public async Task<ApiResult<TenantDto>> Update(
        long id,
        [FromBody] TenantSaveRequest request,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await tenantService.UpdateAsync(id, request, cancellationToken));

    [HttpDelete("{id:long}")]
    [Permission("system:tenant:delete")]
    [OpLog("删除租户", "租户管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken cancellationToken)
    {
        await tenantService.DeleteAsync(id, cancellationToken);
        return ApiResult.Ok();
    }

    [HttpGet("{id:long}/menus")]
    [Permission("system:tenant:other")]
    public async Task<ApiResult<IReadOnlyList<long>>> GetMenuIds(long id, CancellationToken cancellationToken)
        => ApiResult.Ok(await tenantService.GetMenuIdsAsync(id, cancellationToken));

    [HttpPut("{id:long}/menus")]
    [Permission("system:tenant:other")]
    [OpLog("授权租户菜单", "租户管理")]
    public async Task<ApiResult> SetMenus(
        long id,
        [FromBody] SetTenantMenusRequest request,
        CancellationToken cancellationToken)
    {
        await tenantService.SetMenusAsync(id, request.MenuIds, cancellationToken);
        return ApiResult.Ok();
    }
}
