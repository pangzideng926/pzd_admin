using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.MasterData;

/// <summary>
/// 基础数据与仓储库存首批 8 项业务参数定义提供者（Spec §9.8）。
/// </summary>
public sealed class MasterDataParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: "inv.over_receipt_percent",
            Name: "超收比例(%)",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Decimal,
            DefaultValue: "0",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Category, ParamScopeTypes.Global],
            Description: "允许超收的百分比，默认 0（按剩余数量严格控制）");

        yield return new ParamDefinition(
            Key: "inv.fifo_level",
            Name: "先进先出管控级别",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Enum,
            DefaultValue: "none",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Category, ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            EnumOptions:
            [
                new("none", "不管控"),
                new("warn", "提醒"),
                new("strict", "管控"),
                new("strict_by_day", "管控按天")
            ],
            Description: "出库/领料时先进先出校验级别：不管控、越序提醒、严格管控或按天管控");

        yield return new ParamDefinition(
            Key: "inv.fifo_order",
            Name: "先进先出排序依据",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Enum,
            DefaultValue: "in_date",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Category, ParamScopeTypes.Global],
            EnumOptions:
            [
                new("in_date", "入库日期"),
                new("produce_date", "生产日期"),
                new("expire_date", "有效期"),
                new("lot_no", "批号")
            ],
            Description: "先进先出推荐排序依据：入库日期、生产日期、有效期或批号");

        yield return new ParamDefinition(
            Key: "doc.auto_audit",
            Name: "保存即审核",
            Module: "仓储单据",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "单据（尤其 PDA 现场作业单据）保存提交时是否自动审核并执行过账");

        yield return new ParamDefinition(
            Key: "doc.allow_over_issue",
            Name: "是否允许超发",
            Module: "仓储单据",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Category, ParamScopeTypes.Global],
            Description: "出库/领料作业时是否允许超出上游申请或订单数量");

        yield return new ParamDefinition(
            Key: "qm.recheck_max_times",
            Name: "最大复检次数",
            Module: "质量管理",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "2",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "来料检验不合格时允许申请复检的最大次数");

        yield return new ParamDefinition(
            Key: "barcode.container_allow_mixed",
            Name: "容器允许混装不同物料",
            Module: "条码中心",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "同一托盘或周转箱等容器内是否允许混装不同物料的条码");

        yield return new ParamDefinition(
            Key: "stocktake.recount_threshold",
            Name: "盘点复盘差异阈值",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Decimal,
            DefaultValue: "0",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "盘点差异绝对值或比例超过该阈值时必须完成复盘后才能审批");

        yield return new ParamDefinition(
            Key: "stocktake.blind_count",
            Name: "PDA 盘点启用盲盘模式",
            Module: "仓储库存",
            ValueType: ParamValueTypes.Bool,
            DefaultValue: "false",
            Scopes: [ParamScopeTypes.Warehouse, ParamScopeTypes.Global],
            Description: "开启后 PDA 盘点录入隐藏账面数量");
    }
}
