using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// MES 现场执行模块参数键常量。
/// </summary>
public static class MesExecutionParamKeys
{
    public const string OverReportPercent = "mes.over_report_percent";
}

/// <summary>
/// MES 现场执行模块参数定义提供者（注册超报容差比例）。
/// </summary>
public sealed class MesExecutionParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: MesExecutionParamKeys.OverReportPercent,
            Name: "生产报工超报容差(%)",
            Module: "生产制造",
            ValueType: ParamValueTypes.Decimal,
            DefaultValue: "0",
            Scopes: [ParamScopeTypes.Material, ParamScopeTypes.Global],
            Description: "允许工序累计报工总量超出计划数量的百分比容差（0 表示严格不超报）");
    }
}
