using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Inventory;

/// <summary>
/// 库存中心 S1+ 扩展参数定义提供者（独立于基础数据 8 项，保证契约稳定）。
/// </summary>
public sealed class InventoryParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: InventoryParamKeys.EnableReservation,
            Name: "启用库存预留",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "启用后，销售订单等单据审核时建立库存预留（可用 = 在库 − 锁定 − 预留）；关闭时保持一期直入直出路径");

        yield return new ParamDefinition(
            Key: InventoryParamKeys.ScrapPdaRequireApproval,
            Name: "PDA 现场报废需审核",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "开启后 PDA 提交报废单生成草稿待审核；关闭时直接审核过账");
    }
}
