namespace Admin.Server.Features.Mes.Equipment.Services;

/// <summary>
/// S9 B9-04 简版设备 OEE 分析服务契约。
/// </summary>
public interface IMesOeeService
{
    Task<MesOeeOverviewDto> GetOeeAsync(MesOeeQuery query, CancellationToken ct = default);
}
