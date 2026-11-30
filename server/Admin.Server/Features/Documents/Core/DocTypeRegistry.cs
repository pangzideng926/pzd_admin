using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;

namespace Admin.Server.Features.Documents.Core;

/// <summary>
/// 通用单据类型注册表实现：汇总注入的 <see cref="IDocTypeDefinitionProvider"/> 与 <see cref="DocTypeDefinition"/>。
/// </summary>
public sealed class DocTypeRegistry : IDocTypeRegistry
{
    private readonly Dictionary<string, DocTypeDefinition> _definitions = new(StringComparer.OrdinalIgnoreCase);

    public DocTypeRegistry(
        IEnumerable<IDocTypeDefinitionProvider> providers,
        IEnumerable<DocTypeDefinition>? definitions = null)
    {
        ArgumentNullException.ThrowIfNull(providers);

        if (definitions is not null)
        {
            foreach (var def in definitions)
            {
                Register(def);
            }
        }

        foreach (var provider in providers)
        {
            foreach (var def in provider.GetDefinitions())
            {
                Register(def);
            }
        }
    }

    public bool TryGet(string code, out DocTypeDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            definition = default!;
            return false;
        }

        return _definitions.TryGetValue(code.Trim(), out definition!);
    }

    public DocTypeDefinition GetRequired(string code)
    {
        if (!TryGet(code, out var definition))
        {
            throw new BizException($"单据类型 '{code}' 未注册", 404, 404);
        }

        return definition;
    }

    public IReadOnlyList<DocTypeDefinition> GetAll()
        => _definitions.Values
            .OrderBy(d => d.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void Register(DocTypeDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (string.IsNullOrWhiteSpace(def.Code))
        {
            throw new ArgumentException("DocTypeDefinition.Code 不能为空", nameof(def));
        }

        var key = def.Code.Trim();
        _definitions[key] = def with { Code = key };
    }
}
