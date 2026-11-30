using SqlSugar;

namespace Admin.Server.Features.LowCode.Ddl;

public interface ILowCodeDdlExecutor
{
    Task ExecuteAsync(ISqlSugarClient db, DdlDiffResult diff, CancellationToken ct = default);
}
