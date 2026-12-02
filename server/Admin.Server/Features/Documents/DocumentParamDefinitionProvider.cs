using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Documents;

/// <summary>
/// 通用单据治理参数键常量。
/// </summary>
public static class DocumentParamKeys
{
    public const string ForbidSelfAudit = "doc.forbid_self_audit";
}

/// <summary>
/// 通用单据治理业务参数定义提供者（独立于基础数据 8 项，保证架构契约稳定）。
/// </summary>
public sealed class DocumentParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: DocumentParamKeys.ForbidSelfAudit,
            Name: "禁止制单人审核自己的单据",
            Module: "仓储单据",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "启用后，单据创建人（制单人）不能审核自己创建的单据");
    }
}
