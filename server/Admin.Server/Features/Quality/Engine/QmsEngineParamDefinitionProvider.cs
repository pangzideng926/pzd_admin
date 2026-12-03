using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Quality.Engine;

/// <summary>
/// 质量门禁与 GB/T 2828.1 严宽转移参数定义提供者（不修改既有 MasterDataParamDefinitionProvider）。
/// </summary>
public sealed class QmsEngineParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.GateIqcEnabled,
            Name: "启用 IQC 来料质量门禁",
            Module: "质量管理",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "true",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Category, ParamScopeTypes.Global],
            Description: "采购入库等上游作业放行前是否启用 IQC 来料质量门禁检查");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.GateIpqcEnabled,
            Name: "启用 IPQC 过程质量门禁",
            Module: "质量管理",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "true",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Category, ParamScopeTypes.Global],
            Description: "生产工序流转或报工放行前是否启用 IPQC 过程质量门禁检查");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.GateFqcEnabled,
            Name: "启用 FQC 成品质量门禁",
            Module: "质量管理",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "true",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Category, ParamScopeTypes.Global],
            Description: "生产完工入库放行前是否启用 FQC 成品终检质量门禁检查");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.GateOqcEnabled,
            Name: "启用 OQC 出货质量门禁",
            Module: "质量管理",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "true",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Category, ParamScopeTypes.Global],
            Description: "销售发货放行前是否启用 OQC 出货质量门禁检查");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.AqlNormalToTightenedRejects,
            Name: "AQL 正常转加严不接收批数阈值",
            Module: "质量管理",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "2",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "GB/T 2828.1 正常检验窗口期内触发转加严的不接收批数（默认 2）");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.AqlNormalToTightenedWindow,
            Name: "AQL 正常转加严考察窗口批数",
            Module: "质量管理",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "5",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "GB/T 2828.1 正常转加严连续考察批数窗口（默认 5）");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.AqlTightenedToNormalAccepts,
            Name: "AQL 加严转正常连续接收批数阈值",
            Module: "质量管理",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "5",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "GB/T 2828.1 加严检验恢复正常检验所需的连续初次检验接收批数（默认 5）");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.AqlNormalToReducedAccepts,
            Name: "AQL 正常转放宽连续接收批数阈值",
            Module: "质量管理",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "10",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "GB/T 2828.1 正常检验转放宽检验所需的连续接收批数（默认 10）");

        yield return new ParamDefinition(
            Key: QmsEngineParamKeys.AqlTightenedDiscontinueRejects,
            Name: "AQL 加严暂停检验连续不接收批数阈值",
            Module: "质量管理",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "5",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "GB/T 2828.1 加严检验连续不接收达到该批数时标记建议暂停检验（默认 5）");
    }
}
