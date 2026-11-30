using Admin.Server.Features.System.Files.Entities;

namespace Admin.Server.Features.System.Files;

/// <summary>
/// 文件下载/读取业务授权扩展点，供基础数据或自定义业务单据扩展权限判断逻辑。
/// </summary>
public interface IFileAccessChecker
{
    /// <summary>判断是否由当前扩展点处理指定 <paramref name="bizType"/>。</summary>
    bool CanHandle(string bizType);

    /// <summary>判断当前用户是否具有该业务绑定记录的读取/下载权限。</summary>
    Task<bool> HasReadAccessAsync(
        long tenantId,
        long userId,
        SysFileBind bind,
        CancellationToken ct = default);
}
