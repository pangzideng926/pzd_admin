namespace Admin.Server.Features.Documents.Abstractions;

/// <summary>
/// 单据类型声明提供者接口（业务模块向单据内核注册 <see cref="DocTypeDefinition"/>）。
/// </summary>
public interface IDocTypeDefinitionProvider
{
    IEnumerable<DocTypeDefinition> GetDefinitions();
}

/// <summary>
/// 单据类型注册表接口：汇总已注册单据类型并按编码快速检索。
/// </summary>
public interface IDocTypeRegistry
{
    bool TryGet(string code, out DocTypeDefinition definition);
    DocTypeDefinition GetRequired(string code);
    IReadOnlyList<DocTypeDefinition> GetAll();
}
