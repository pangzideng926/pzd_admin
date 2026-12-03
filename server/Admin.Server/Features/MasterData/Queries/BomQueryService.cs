using System.Globalization;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// BOM 查询与基于 DFS 的父子环路检测服务（Spec §9.6）。
/// </summary>
public sealed class BomQueryService(ISqlSugarClient db) : IBomQueryService
{
    public async Task ValidateBomNoCycleAsync(
        long parentMaterialId,
        IEnumerable<long> childMaterialIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(childMaterialIds);
        if (parentMaterialId <= 0)
        {
            throw new BizException("BOM 父件物料无效", 422, 422);
        }

        var proposedChildren = childMaterialIds.Where(id => id > 0).Distinct().ToList();
        if (proposedChildren.Count == 0)
        {
            return;
        }

        // 快速自环检查
        if (proposedChildren.Contains(parentMaterialId))
        {
            var codeMap = await LoadMaterialCodeMapAsync([parentMaterialId], ct);
            var label = FormatMaterialLabel(parentMaterialId, codeMap);
            throw new BizException($"BOM 存在循环引用：{label} -> {label}", 422, 422);
        }

        var activeBoms = await db.Queryable<MdBom>()
            .Where(b => b.DocStatus != MesMasterDocStatus.Disabled
                        && (b.Status == MasterDataStatus.Enabled || b.DocStatus == MesMasterDocStatus.Audited))
            .ToListAsync(ct);

        var otherBomIds = activeBoms
            .Where(b => b.ParentMaterialId != parentMaterialId)
            .Select(b => b.Id)
            .ToList();

        var adjacency = new Dictionary<long, List<long>>
        {
            [parentMaterialId] = proposedChildren
        };

        if (otherBomIds.Count > 0)
        {
            var allLines = await db.Queryable<MdBomLine>()
                .Where(l => otherBomIds.Contains(l.HeaderId))
                .OrderBy(l => l.Sort, OrderByType.Asc)
                .OrderBy(l => l.Id, OrderByType.Asc)
                .ToListAsync(ct);

            var allSubs = await db.Queryable<MdBomSubstitute>()
                .Where(s => otherBomIds.Contains(s.BomId) && s.Status == MasterDataStatus.Enabled)
                .OrderBy(s => s.Priority, OrderByType.Asc)
                .OrderBy(s => s.Id, OrderByType.Asc)
                .ToListAsync(ct);

            var parentByBomId = activeBoms.ToDictionary(b => b.Id, b => b.ParentMaterialId);
            foreach (var line in allLines)
            {
                if (!parentByBomId.TryGetValue(line.HeaderId, out var pId) || pId == parentMaterialId)
                {
                    continue;
                }

                AddAdjacencyEdge(adjacency, pId, line.ChildMaterialId);
            }

            foreach (var sub in allSubs)
            {
                if (!parentByBomId.TryGetValue(sub.BomId, out var pId) || pId == parentMaterialId)
                {
                    continue;
                }

                AddAdjacencyEdge(adjacency, pId, sub.SubstituteMaterialId);
            }
        }

        var path = new List<long>();
        var onStack = new HashSet<long>();
        var visited = new HashSet<long>();

        var cycle = FindCycleDfs(parentMaterialId, adjacency, path, onStack, visited);
        if (cycle is not null)
        {
            var codeMap = await LoadMaterialCodeMapAsync(cycle, ct);
            var formatted = string.Join(" -> ", cycle.Select(id => FormatMaterialLabel(id, codeMap)));
            throw new BizException($"BOM 存在循环引用：{formatted}", 422, 422);
        }
    }

    public async Task ValidateBomByIdNoCycleAsync(long bomId, CancellationToken ct = default)
    {
        var bom = await db.Queryable<MdBom>()
            .Where(b => b.Id == bomId)
            .FirstAsync(ct)
            ?? throw new BizException("BOM 不存在", 404, 404);

        var lines = await db.Queryable<MdBomLine>()
            .Where(l => l.HeaderId == bomId)
            .ToListAsync(ct);

        var childIds = lines.Select(l => l.ChildMaterialId).ToList();
        var subIds = (await db.Queryable<MdBomSubstitute>()
                .Where(s => s.BomId == bomId && s.Status == MasterDataStatus.Enabled)
                .Select(s => s.SubstituteMaterialId)
                .ToListAsync(ct));
        childIds.AddRange(subIds);

        await ValidateBomNoCycleAsync(bom.ParentMaterialId, childIds, ct);
    }

    public async Task<MdBom?> GetActiveBomByMaterialAsync(
        long parentMaterialId,
        DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        var targetDate = (asOfDate ?? DateTime.UtcNow).Date;
        return await db.Queryable<MdBom>()
            .Where(b => b.ParentMaterialId == parentMaterialId
                        && b.DocStatus != MesMasterDocStatus.Disabled
                        && (b.Status == MasterDataStatus.Enabled || b.DocStatus == MesMasterDocStatus.Audited)
                        && b.EffectiveDate <= targetDate
                        && (b.EffectiveTo == null || b.EffectiveTo >= targetDate))
            .OrderBy(b => b.Status, OrderByType.Desc)
            .OrderBy(b => b.DocStatus, OrderByType.Desc)
            .OrderBy(b => b.IsDefault, OrderByType.Desc)
            .OrderBy(b => b.EffectiveDate, OrderByType.Desc)
            .OrderBy(b => b.Id, OrderByType.Desc)
            .FirstAsync(ct);
    }

    public async Task<IReadOnlyList<BomLineDetailDto>> GetActiveBomLinesAsync(
        long parentMaterialId,
        CancellationToken ct = default)
    {
        var bom = await GetActiveBomByMaterialAsync(parentMaterialId, null, ct);
        if (bom is null)
        {
            return [];
        }

        var lines = await db.Queryable<MdBomLine>()
            .Where(l => l.HeaderId == bom.Id)
            .OrderBy(l => l.Sort, OrderByType.Asc)
            .OrderBy(l => l.Id, OrderByType.Asc)
            .ToListAsync(ct);

        if (lines.Count == 0)
        {
            return [];
        }

        var childIds = lines.Select(l => l.ChildMaterialId).Distinct().ToList();
        var materials = (await db.Queryable<MdMaterial>().Where(m => childIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);

        return lines.Select(l =>
        {
            materials.TryGetValue(l.ChildMaterialId, out var child);
            return new BomLineDetailDto(
                LineId: l.Id,
                ChildMaterialId: l.ChildMaterialId,
                ChildMaterialCode: child?.Code ?? string.Empty,
                ChildMaterialName: child?.Name ?? string.Empty,
                Qty: l.Qty,
                UomId: l.UomId,
                ScrapRate: l.ScrapRate,
                IssueMode: l.IssueMode);
        }).ToList();
    }

    private static void AddAdjacencyEdge(Dictionary<long, List<long>> adjacency, long parentId, long childId)
    {
        if (childId <= 0)
        {
            return;
        }

        if (!adjacency.TryGetValue(parentId, out var list))
        {
            list = [];
            adjacency[parentId] = list;
        }

        if (!list.Contains(childId))
        {
            list.Add(childId);
        }
    }

    private static List<long>? FindCycleDfs(
        long current,
        Dictionary<long, List<long>> adjacency,
        List<long> path,
        HashSet<long> onStack,
        HashSet<long> visited)
    {
        path.Add(current);
        onStack.Add(current);

        if (adjacency.TryGetValue(current, out var children))
        {
            foreach (var next in children)
            {
                if (onStack.Contains(next))
                {
                    var startIdx = path.IndexOf(next);
                    var cycle = path.GetRange(startIdx, path.Count - startIdx);
                    cycle.Add(next);
                    return cycle;
                }

                if (!visited.Contains(next))
                {
                    var subCycle = FindCycleDfs(next, adjacency, path, onStack, visited);
                    if (subCycle is not null)
                    {
                        return subCycle;
                    }
                }
            }
        }

        onStack.Remove(current);
        path.RemoveAt(path.Count - 1);
        visited.Add(current);
        return null;
    }

    private async Task<Dictionary<long, string>> LoadMaterialCodeMapAsync(IEnumerable<long> materialIds, CancellationToken ct)
    {
        var ids = materialIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<long, string>();
        }

        var rows = await db.Queryable<MdMaterial>()
            .Where(m => ids.Contains(m.Id))
            .Select(m => new { m.Id, m.Code })
            .ToListAsync(ct);

        return rows.ToDictionary(x => x.Id, x => x.Code);
    }

    private static string FormatMaterialLabel(long materialId, IReadOnlyDictionary<long, string> codeMap)
        => codeMap.TryGetValue(materialId, out var code) && !string.IsNullOrWhiteSpace(code)
            ? code
            : materialId.ToString(CultureInfo.InvariantCulture);
}
