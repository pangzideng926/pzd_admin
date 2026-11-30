using Admin.Framework.Auth;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Extensibility;

/// <summary>
/// 低代码扩展点元数据响应 DTO。
/// </summary>
public sealed class ExtensibilityCatalogDto
{
    public IReadOnlyList<PageHandlerDescriptor> Handlers { get; init; } = [];
    public IReadOnlyList<PageActionDescriptor> Actions { get; init; } = [];
}

/// <summary>
/// 低代码扩展点查询控制器（供表单配置器读取已注册处理器与自定义操作）。
/// </summary>
[ApiController]
[Route("api/v1/lc/extensibility")]
public sealed class LowCodeExtensibilityController(IPageExtensibilityRegistry registry) : ControllerBase
{
    /// <summary>获取已注册的页面处理器与自定义操作清单。</summary>
    [HttpGet]
    [Permission("lowcode:page:select")]
    public ApiResult<ExtensibilityCatalogDto> GetCatalog()
        => ApiResult.Ok(new ExtensibilityCatalogDto
        {
            Handlers = registry.ListHandlers(),
            Actions = registry.ListActions()
        });
}
