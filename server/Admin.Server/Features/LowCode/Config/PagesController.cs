using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Publish;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 低代码页面配置与发布控制器（路由前缀 <c>/api/v1/lc/pages</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc/pages")]
public sealed class PagesController(
    IPageConfigService pageConfigService,
    IPagePublishService pagePublishService) : ControllerBase
{
    /// <summary>分页查询低代码页面列表。</summary>
    [HttpGet]
    [Permission("lowcode:page:select")]
    public async Task<ApiResult<PagedResult<PageDto>>> GetPage(
        [FromQuery] PageListQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await pageConfigService.GetPageAsync(query, ct));

    /// <summary>查询全部低代码页面（不分页）。</summary>
    [HttpGet("all")]
    [Permission("lowcode:page:select")]
    public async Task<ApiResult<List<PageDto>>> GetAll([FromQuery] int? status, CancellationToken ct)
        => ApiResult.Ok(await pageConfigService.GetAllAsync(status, ct));

    /// <summary>根据 ID 获取页面详情。</summary>
    [HttpGet("{id:long}")]
    [Permission("lowcode:page:select")]
    public async Task<ApiResult<PageDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await pageConfigService.GetByIdAsync(id, ct));

    /// <summary>获取页面历史发布版本列表。</summary>
    [HttpGet("{id:long}/versions")]
    [Permission("lowcode:page:select")]
    public async Task<ApiResult<List<PageVersionDto>>> GetVersions(long id, CancellationToken ct)
        => ApiResult.Ok(await pageConfigService.GetVersionsAsync(id, ct));

    /// <summary>新建低代码页面草稿。</summary>
    [HttpPost]
    [Permission("lowcode:page:create")]
    [OpLog("新增低代码页面", "低代码")]
    public async Task<ApiResult<PageDto>> Create([FromBody] PageSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await pageConfigService.CreateAsync(request, ct));

    /// <summary>更新低代码页面草稿（已发布页面不可修改编码、存储方式与绑定的系统数据源）。</summary>
    [HttpPut("{id:long}")]
    [Permission("lowcode:page:update")]
    [OpLog("编辑低代码页面", "低代码")]
    public async Task<ApiResult<PageDto>> Update(long id, [FromBody] PageSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await pageConfigService.UpdateAsync(id, request, ct));

    /// <summary>软删除低代码页面。</summary>
    [HttpDelete("{id:long}")]
    [Permission("lowcode:page:delete")]
    [OpLog("删除低代码页面", "低代码")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await pageConfigService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }

    /// <summary>发布前预览物理结构 DDL 变更差异。</summary>
    [HttpPost("{id:long}/publish-preview")]
    [Permission("lowcode:page:other")]
    public async Task<ApiResult<PublishPreviewDto>> PublishPreview(long id, CancellationToken ct)
        => ApiResult.Ok(await pagePublishService.PreviewAsync(id, ct));

    /// <summary>发布低代码页面（执行 DDL、保存版本快照、同步菜单与按钮权限）。</summary>
    [HttpPost("{id:long}/publish")]
    [Permission("lowcode:page:other")]
    [OpLog("发布低代码页面", "低代码")]
    public async Task<IActionResult> Publish(
        long id,
        [FromBody] PublishPageRequest? request,
        CancellationToken ct)
    {
        var outcome = await pagePublishService.PublishAsync(id, request ?? new PublishPageRequest(), ct);
        if (outcome.RequiresConfirmation)
        {
            return StatusCode(
                StatusCodes.Status409Conflict,
                ApiResult.Fail(
                    40901,
                    "存在有损变更，需二次确认后发布",
                    new
                    {
                        requiresConfirmation = true,
                        changes = outcome.Changes
                    }));
        }

        return Ok(ApiResult.Ok(outcome.Page!));
    }
}
