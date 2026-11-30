using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码命令管线幂等请求记录实体，对应表 <c>lc_command_request</c>。
/// 用于在 24 小时窗口内基于 <c>Idempotency-Key</c> 或业务去重键返回首次执行结果。
/// </summary>
[SugarTable("lc_command_request")]
public class LcCommandRequest : EntityBase
{
    /// <summary>请求幂等键（租户 + 用户维度下唯一）。</summary>
    [SugarColumn(ColumnName = "idempotency_key", Length = 128)]
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>发起命令的用户 ID。</summary>
    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    /// <summary>目标低代码页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>命令类型（create / update / delete / status / action / pull / convert）。</summary>
    [SugarColumn(ColumnName = "command_type", Length = 64)]
    public string CommandType { get; set; } = string.Empty;

    /// <summary>可选业务去重键（例如暂收单号 + 批号）。</summary>
    [SugarColumn(ColumnName = "biz_dedup_key", Length = 128, IsNullable = true)]
    public string? BizDedupKey { get; set; }

    /// <summary>首次执行响应体 JSON 快照。</summary>
    [SugarColumn(ColumnName = "result_json", ColumnDataType = "text")]
    public string ResultJson { get; set; } = string.Empty;

    /// <summary>首次执行 HTTP 状态码。</summary>
    [SugarColumn(ColumnName = "http_status_code")]
    public int HttpStatusCode { get; set; } = 200;

    /// <summary>幂等记录过期时间（UTC）。</summary>
    [SugarColumn(ColumnName = "expire_at")]
    public DateTime ExpireAt { get; set; }
}
