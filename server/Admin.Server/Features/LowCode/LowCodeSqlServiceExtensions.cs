using Admin.Server.Features.LowCode.Datasources;
using Admin.Server.Features.LowCode.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.LowCode;

/// <summary>
/// 低代码 SQL 数据源、用户偏好、导出打印与列表汇总服务注册扩展。
/// </summary>
public static class LowCodeSqlServiceExtensions
{
    /// <summary>注册 SQL 数据源执行/管理、用户查询方案与列偏好、导出/打印组装及列表汇总服务。</summary>
    public static IServiceCollection AddLowCodeSqlAndPrefsServices(this IServiceCollection services)
    {
        services.TryAddScoped<ISqlDatasourceExecutor, SqlDatasourceExecutor>();
        services.TryAddScoped<ISqlDatasourceService, SqlDatasourceService>();
        services.TryAddScoped<ILowCodeUserPrefsService, LowCodeUserPrefsService>();
        services.TryAddScoped<LowCodeSummaryCalculator>();
        services.TryAddScoped<ILowCodeSummaryService>(sp => sp.GetRequiredService<LowCodeSummaryCalculator>());
        services.TryAddScoped<ILowCodeExportPrintService, LowCodeExportPrintService>();
        services.TryAddScoped<ILowCodeImportService, LowCodeImportService>();

        return services;
    }
}
