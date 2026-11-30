using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Posts;

[ApiController]
[Route("api/v1/posts")]
public sealed class PostsController(IPostService postService) : ControllerBase
{
    [HttpGet]
    [Permission("system:post:select")]
    public async Task<ApiResult<PagedResult<PostDto>>> GetPage([FromQuery] PostPageQuery query, CancellationToken ct)
        => ApiResult.Ok(await postService.GetPageAsync(query, ct));

    [HttpGet("all")]
    [Permission("system:post:select")]
    public async Task<ApiResult<List<PostDto>>> GetAll([FromQuery] int? status, CancellationToken ct)
        => ApiResult.Ok(await postService.GetAllAsync(status, ct));

    [HttpGet("{id:long}")]
    [Permission("system:post:select")]
    public async Task<ApiResult<PostDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await postService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:post:create")]
    [OpLog("新增岗位", "岗位管理")]
    public async Task<ApiResult<PostDto>> Create([FromBody] PostSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await postService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:post:update")]
    [OpLog("修改岗位", "岗位管理")]
    public async Task<ApiResult<PostDto>> Update(long id, [FromBody] PostSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await postService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:post:delete")]
    [OpLog("删除岗位", "岗位管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await postService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
