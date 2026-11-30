using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Roles;

/// <summary>
/// 页面维度“角色 × 字段”权限矩阵控制器（路由前缀 <c>/api/v1/lc/pages/{pageId}/field-perms</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc/pages/{pageId:long}/field-perms")]
public sealed class PageFieldPermController(IFieldPermService fieldPermService) : ControllerBase
{
    /// <summary>获取页面所有启用角色与全部字段的权限矩阵。</summary>
    [HttpGet]
    [Permission("lowcode:page:select")]
    public async Task<ApiResult<PageFieldPermMatrixDto>> GetMatrix(long pageId, CancellationToken ct)
        => ApiResult.Ok(await fieldPermService.GetPageMatrixAsync(pageId, ct));

    /// <summary>事务覆盖保存页面的“角色 × 字段”权限矩阵并刷新权限缓存。</summary>
    [HttpPut]
    [Permission("lowcode:page:update")]
    [OpLog("配置页面字段权限矩阵", "低代码")]
    public async Task<ApiResult> SaveMatrix(
        long pageId,
        [FromBody] SavePageFieldPermsRequest request,
        CancellationToken ct)
    {
        await fieldPermService.SavePageMatrixAsync(pageId, request, ct);
        return ApiResult.Ok();
    }
}
