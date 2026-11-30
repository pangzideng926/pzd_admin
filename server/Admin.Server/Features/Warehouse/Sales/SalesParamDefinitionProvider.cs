using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Sales.Entities;

namespace Admin.Server.Features.Warehouse.Sales;

/// <summary>
/// 销售仓储业务参数定义提供者（注册 <c>sales.return_inspect</c>）。
/// </summary>
public sealed class SalesParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: SalesParamKeys.ReturnInspect,
            Name: "销售退货是否需检",
            Module: "销售仓储",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "销售退货单审核与执行前是否强制要求完成退货质量检验并判定合格/不合格数量");
    }
}
