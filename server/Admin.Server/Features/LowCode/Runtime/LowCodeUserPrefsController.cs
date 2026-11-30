using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码用户查询方案与列展示偏好控制器（路由前缀 <c>/api/v1/lc</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc")]
public sealed class LowCodeUserPrefsController(ILowCodeUserPrefsService userPrefsService) : ControllerBase
{
    /// <summary>获取当前用户在指定页面的全部查询方案。</summary>
    [HttpGet("{code}/schemes")]
    public async Task<ApiResult<List<UserSchemeDto>>> GetSchemes(string code, CancellationToken ct)
        => ApiResult.Ok(await userPrefsService.GetSchemesAsync(code, ct));

    /// <summary>新增当前用户在指定页面的查询方案。</summary>
    [HttpPost("{code}/schemes")]
    public async Task<ApiResult<UserSchemeDto>> CreateScheme(
        string code,
        [FromBody] SaveUserSchemeRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await userPrefsService.CreateSchemeAsync(code, request, ct));

    /// <summary>修改当前用户在指定页面的查询方案。</summary>
    [HttpPut("{code}/schemes/{id:long}")]
    public async Task<ApiResult<UserSchemeDto>> UpdateScheme(
        string code,
        long id,
        [FromBody] SaveUserSchemeRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await userPrefsService.UpdateSchemeAsync(code, id, request, ct));

    /// <summary>删除当前用户在指定页面的查询方案。</summary>
    [HttpDelete("{code}/schemes/{id:long}")]
    public async Task<ApiResult> DeleteScheme(string code, long id, CancellationToken ct)
    {
        await userPrefsService.DeleteSchemeAsync(code, id, ct);
        return ApiResult.Ok();
    }

    /// <summary>获取当前用户在指定页面的列展示偏好。</summary>
    [HttpGet("{code}/columns")]
    public async Task<ApiResult<UserColumnsDto>> GetColumns(string code, CancellationToken ct)
        => ApiResult.Ok(await userPrefsService.GetColumnsAsync(code, ct));

    /// <summary>保存当前用户在指定页面的列展示偏好。</summary>
    [HttpPut("{code}/columns")]
    public async Task<ApiResult<UserColumnsDto>> SaveColumns(
        string code,
        [FromBody] SaveUserColumnsRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await userPrefsService.SaveColumnsAsync(code, request, ct));
}
