namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 系统表数据源与写入适配器注册表接口。
/// </summary>
public interface ISystemPageSourceRegistry
{
    ISystemPageSource? GetSource(string code);
    ISystemPageWriter? GetWriter(string sourceCode);
    IReadOnlyList<SystemPageSourceDescriptor> ListSources();
}
