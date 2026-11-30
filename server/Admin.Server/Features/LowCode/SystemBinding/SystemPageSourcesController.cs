using Admin.Framework.Auth;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 低代码可绑定系统数据源查询控制器（路由 <c>/api/v1/lowcode/system-sources</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lowcode/system-sources")]
public sealed class SystemPageSourcesController(ISystemPageSourceRegistry registry) : ControllerBase
{
    /// <summary>获取全部已注册的系统表数据源元信息。</summary>
    [HttpGet]
    [Permission("lowcode:page:select")]
    public ApiResult<IReadOnlyList<SystemPageSourceDescriptor>> GetAll()
        => ApiResult.Ok(registry.ListSources());
}
