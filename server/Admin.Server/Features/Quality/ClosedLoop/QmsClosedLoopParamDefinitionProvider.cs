using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.System.Params;

namespace Admin.Server.Features.Quality.ClosedLoop;

/// <summary>
/// S8 供应商质量绩效与预警参数定义提供者。
/// </summary>
public sealed class QmsClosedLoopParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: QmsClosedLoopParamKeys.SupplierWarningScoreThreshold,
            Name: "供应商质量绩效预警分数阈值",
            Module: "质量管理",
            ValueType: ParamValueTypes.Decimal,
            DefaultValue: "70",
            Scopes: [ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "供应商周期质量绩效分低于该阈值时自动标记预警（WarningFlag=true，默认 70 分）");

        yield return new ParamDefinition(
            Key: QmsClosedLoopParamKeys.SupplierRejectRateWarningThreshold,
            Name: "供应商批退率预警阈值（%）",
            Module: "质量管理",
            ValueType: ParamValueTypes.Decimal,
            DefaultValue: "10",
            Scopes: [ParamScopeTypes.Partner, ParamScopeTypes.Global],
            Description: "供应商周期来料批退率高于该百分比阈值时自动标记预警（默认 10%）");
    }
}
