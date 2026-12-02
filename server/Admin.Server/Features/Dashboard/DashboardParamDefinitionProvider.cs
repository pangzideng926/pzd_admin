using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Dashboard;

/// <summary>
/// 首页工作台与库存预警参数定义提供者。
/// </summary>
public sealed class DashboardParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: InventoryParamKeys.ExpiryWarnDays,
            Name: "临期预警天数",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "30",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "物料或条码距离有效期到期小于等于该天数时在工作台触发临期预警，默认 30 天");
    }
}
