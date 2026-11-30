using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Params;
using Microsoft.AspNetCore.Http;

namespace Admin.Server.Features.Documents.SystemBinding;

/// <summary>
/// 将 <see cref="IDocTypeRegistry"/> 中的全部单据类型声明动态投影为低代码可绑定的数据源与写入适配器。
/// </summary>
public sealed class DocumentSystemPageBindingProvider(
    IDocTypeRegistry docTypeRegistry,
    IDocumentCommands documentCommands,
    IEnumerable<IDocumentGate> gates,
    IParamResolver paramResolver,
    IHttpContextAccessor? httpContextAccessor = null) : ISystemPageBindingProvider
{
    public IEnumerable<ISystemPageSource> GetSources()
        => docTypeRegistry.GetAll().Select(def => new DocumentSystemPageSource(def));

    public IEnumerable<ISystemPageWriter> GetWriters()
        => docTypeRegistry.GetAll().Select(def => new DocumentSystemPageWriter(
            def,
            documentCommands,
            gates,
            paramResolver,
            httpContextAccessor));
}
