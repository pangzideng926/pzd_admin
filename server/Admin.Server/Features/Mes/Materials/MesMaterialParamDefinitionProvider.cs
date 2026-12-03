using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Mes.Materials;

/// <summary>
/// MES 投料与倒扣业务参数定义提供者（S4 B4-03）。
/// </summary>
public sealed class MesMaterialParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: MesMaterialParamKeys.BackflushNegativePolicy,
            Name: "倒扣料库存不足处理策略",
            Module: "生产制造",
            ValueType: ParamValueTypes.Enum,
            DefaultValue: MesBackflushPolicies.Block,
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            EnumOptions:
            [
                new ParamEnumOption(MesBackflushPolicies.Block, "阻止倒扣并返回422"),
                new ParamEnumOption(MesBackflushPolicies.ShortageToStocktake, "允许记差异并自动生成盘点计划")
            ],
            Description: "倒扣料可用库存不足时的处理策略：block=阻止报工/倒扣并返回422；shortage_to_stocktake=扣减实际可用库存、记录差异数量并自动生成盘点差异计划");
    }
}
