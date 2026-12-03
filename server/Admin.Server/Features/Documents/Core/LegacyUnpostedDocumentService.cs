using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Entities;
using SqlSugar;

namespace Admin.Server.Features.Documents.Core;

public sealed record LegacyUnpostedDocumentDto(
    string DocType,
    string DocTypeName,
    long DocumentId,
    string DocNo,
    int DocStatus,
    int Progress,
    long? WarehouseId,
    DateTime? AuditedAt,
    DateTime CreatedAt);

public sealed record LegacyUnpostedSummaryDto(
    int TotalCount,
    IReadOnlyList<string> DocTypesChecked,
    IReadOnlyList<LegacyUnpostedDocumentDto> Items);

public sealed class LegacyUnpostedRemediateRequest
{
    public string? DocType { get; set; }
    public IReadOnlyList<long>? DocumentIds { get; set; }
    public bool DryRun { get; set; }
}

public sealed record LegacyUnpostedRemediationItemDto(
    string DocType,
    string DocTypeName,
    long DocumentId,
    string DocNo,
    string Status,
    long? PostingId,
    string Message);

public sealed record LegacyUnpostedRemediationResultDto(
    int TotalScanned,
    int RemediatedCount,
    int SkippedCount,
    int FailedCount,
    IReadOnlyList<LegacyUnpostedRemediationItemDto> Items);

public interface ILegacyUnpostedDocumentService
{
    Task<LegacyUnpostedSummaryDto> DetectAsync(string? docType = null, CancellationToken ct = default);
    Task<LegacyUnpostedRemediationResultDto> RemediateAsync(LegacyUnpostedRemediateRequest? request = null, CancellationToken ct = default);
}

/// <summary>
/// 历史遗留“已审核但未过账”单据检测与幂等补过账服务：
/// 完全基于 <see cref="IDocTypeRegistry"/> 元数据识别具备“审核即过账”能力的单据类型，不硬编码具体单据名称。
/// </summary>
public sealed partial class LegacyUnpostedDocumentService(
    ISqlSugarClient db,
    IDocTypeRegistry registry,
    IDocumentCommands documentCommands,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : ILegacyUnpostedDocumentService
{
    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex SafeTableNameRegex();

    public static bool IsAuditPostingDocType(DocTypeDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (def.Category != DocCategory.Business || def.AuditMode != DocAuditMode.ConfirmAudit)
        {
            return false;
        }

        if (def.Execution.TryGetValue(DocAction.Audit, out var auditExec)
            && auditExec.PostingMode is DocPostingMode.StockInbound
                or DocPostingMode.StockOutbound
                or DocPostingMode.StockMove
                or DocPostingMode.StockTransitOut
                or DocPostingMode.StockTransitIn)
        {
            return true;
        }

        var executeDisabled = !def.States.TryGetRule(DocAction.Execute, out var execRule) || !execRule.Enabled;
        if (!executeDisabled || def.Extensions.Count == 0)
        {
            return false;
        }

        var hasAutoAudit = auditExec?.SupportsAutoAudit == true;
        var hasReverseOnUnaudit = def.Execution.TryGetValue(DocAction.Unaudit, out var unauditExec) && unauditExec.ReverseOnAction;
        var hasAuditLinesGate = def.Gates.Any(g => g.Stage == DocGateStage.Audit && g.GateCode == DocumentGateCodes.LinesNotEmpty);

        return hasAutoAudit || hasReverseOnUnaudit || hasAuditLinesGate;
    }

    public async Task<LegacyUnpostedSummaryDto> DetectAsync(string? docType = null, CancellationToken ct = default)
    {
        var definitions = ResolveTargetDefinitions(docType);
        if (definitions.Count == 0)
        {
            return new LegacyUnpostedSummaryDto(0, [], []);
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;

        var activePostings = db.DbMaintenance.IsAnyTable("inv_posting", false)
            ? await db.Queryable<InvPosting>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && !p.IsReversed && p.Action != "reverse")
                .Select(p => new { p.Id, p.SourcePage, p.SourceId })
                .ToListAsync(ct)
            : [];

        var postedDocKeys = activePostings
            .Select(p => (Page: p.SourcePage.Trim().ToLowerInvariant(), p.SourceId))
            .ToHashSet();
        var activePostingIds = activePostings
            .Select(p => p.Id)
            .ToHashSet();

        var items = new List<LegacyUnpostedDocumentDto>();
        var checkedCodes = new List<string>(definitions.Count);

        foreach (var def in definitions)
        {
            var headerTable = def.Tables.HeaderTable?.Trim() ?? string.Empty;
            if (!SafeTableNameRegex().IsMatch(headerTable) || !db.DbMaintenance.IsAnyTable(headerTable, false))
            {
                continue;
            }

            checkedCodes.Add(def.Code);
            var cols = db.DbMaintenance.GetColumnInfosByTableName(headerTable, false)
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (!cols.Contains("id") || !cols.Contains("doc_status") || !cols.Contains("progress"))
            {
                continue;
            }

            var selectCols = new List<string> { "\"id\"", "\"doc_status\"", "\"progress\"" };
            var hasDocNo = cols.Contains("doc_no");
            var hasPostingId = cols.Contains("posting_id");
            var hasWarehouseId = cols.Contains("warehouse_id");
            var hasAuditedAt = cols.Contains("audited_at");
            var hasCreatedAt = cols.Contains("created_at");

            if (hasDocNo) selectCols.Add("\"doc_no\"");
            if (hasPostingId) selectCols.Add("\"posting_id\"");
            if (hasWarehouseId) selectCols.Add("\"warehouse_id\"");
            if (hasAuditedAt) selectCols.Add("\"audited_at\"");
            if (hasCreatedAt) selectCols.Add("\"created_at\"");

            var sql = $"SELECT {string.Join(", ", selectCols)} FROM \"{headerTable}\" " +
                      "WHERE \"doc_status\" = @audited AND \"progress\" < @completed" +
                      (cols.Contains("tenant_id") ? " AND \"tenant_id\" = @tenantId" : string.Empty) +
                      (cols.Contains("is_deleted") ? " AND \"is_deleted\" = 0" : string.Empty) +
                      " ORDER BY \"id\" ASC";

            var dt = await db.Ado.GetDataTableAsync(sql, new[]
            {
                new SugarParameter("@audited", DocStatuses.Audited),
                new SugarParameter("@completed", DocProgresses.Completed),
                new SugarParameter("@tenantId", tenantId)
            });

            var normalizedCode = def.Code.Trim().ToLowerInvariant();
            foreach (DataRow row in dt.Rows)
            {
                var id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                if (postedDocKeys.Contains((normalizedCode, id)))
                {
                    continue;
                }

                if (hasPostingId && row["posting_id"] is not null and not DBNull)
                {
                    var pid = Convert.ToInt64(row["posting_id"], CultureInfo.InvariantCulture);
                    if (pid > 0 && activePostingIds.Contains(pid))
                    {
                        continue;
                    }
                }

                var docNo = hasDocNo && row["doc_no"] is not null and not DBNull
                    ? Convert.ToString(row["doc_no"], CultureInfo.InvariantCulture) ?? string.Empty
                    : id.ToString(CultureInfo.InvariantCulture);
                var docStatus = Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);
                var progress = Convert.ToInt32(row["progress"], CultureInfo.InvariantCulture);
                long? whId = hasWarehouseId && row["warehouse_id"] is not null and not DBNull
                    ? Convert.ToInt64(row["warehouse_id"], CultureInfo.InvariantCulture)
                    : null;
                DateTime? auditedAt = hasAuditedAt && row["audited_at"] is not null and not DBNull
                    ? Convert.ToDateTime(row["audited_at"], CultureInfo.InvariantCulture)
                    : null;
                var createdAt = hasCreatedAt && row["created_at"] is not null and not DBNull
                    ? Convert.ToDateTime(row["created_at"], CultureInfo.InvariantCulture)
                    : DateTime.MinValue;

                items.Add(new LegacyUnpostedDocumentDto(
                    DocType: def.Code,
                    DocTypeName: def.Name,
                    DocumentId: id,
                    DocNo: docNo,
                    DocStatus: docStatus,
                    Progress: progress,
                    WarehouseId: whId,
                    AuditedAt: auditedAt,
                    CreatedAt: createdAt));
            }
        }

        return new LegacyUnpostedSummaryDto(items.Count, checkedCodes, items);
    }

    public async Task<LegacyUnpostedRemediationResultDto> RemediateAsync(
        LegacyUnpostedRemediateRequest? request = null,
        CancellationToken ct = default)
    {
        var summary = await DetectAsync(request?.DocType, ct);
        var idFilter = request?.DocumentIds is { Count: > 0 }
            ? request.DocumentIds.ToHashSet()
            : null;

        var candidates = idFilter is null
            ? summary.Items
            : summary.Items.Where(x => idFilter.Contains(x.DocumentId)).ToList();

        var results = new List<LegacyUnpostedRemediationItemDto>(candidates.Count);
        var remediated = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var cand in candidates)
        {
            if (request?.DryRun == true)
            {
                results.Add(new LegacyUnpostedRemediationItemDto(
                    cand.DocType,
                    cand.DocTypeName,
                    cand.DocumentId,
                    cand.DocNo,
                    "dry_run",
                    null,
                    "预检命中：已审核但尚未过账"));
                continue;
            }

            try
            {
                var outcome = await documentCommands.RemediateLegacyUnpostedAsync(cand.DocType, cand.DocumentId, ct);
                if (string.Equals(outcome.Status, "remediated", StringComparison.OrdinalIgnoreCase))
                {
                    remediated++;
                }
                else
                {
                    skipped++;
                }

                results.Add(new LegacyUnpostedRemediationItemDto(
                    cand.DocType,
                    cand.DocTypeName,
                    cand.DocumentId,
                    string.IsNullOrWhiteSpace(outcome.DocNo) ? cand.DocNo : outcome.DocNo,
                    outcome.Status,
                    outcome.PostingId,
                    outcome.Message));
            }
            catch (Exception ex)
            {
                failed++;
                results.Add(new LegacyUnpostedRemediationItemDto(
                    cand.DocType,
                    cand.DocTypeName,
                    cand.DocumentId,
                    cand.DocNo,
                    "failed",
                    null,
                    ex.Message));
            }
        }

        return new LegacyUnpostedRemediationResultDto(
            TotalScanned: candidates.Count,
            RemediatedCount: remediated,
            SkippedCount: skipped,
            FailedCount: failed,
            Items: results);
    }

    private IReadOnlyList<DocTypeDefinition> ResolveTargetDefinitions(string? docType)
    {
        if (!string.IsNullOrWhiteSpace(docType))
        {
            var def = registry.GetRequired(docType);
            return IsAuditPostingDocType(def) ? [def] : [];
        }

        return registry.GetAll()
            .Where(IsAuditPostingDocType)
            .ToList();
    }
}
