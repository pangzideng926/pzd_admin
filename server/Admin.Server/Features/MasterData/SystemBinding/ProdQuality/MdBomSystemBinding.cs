using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// <c>md_bom</c> 物料清单系统表数据源声明（含明细表 <c>lines</c> -> <c>md_bom_line</c>，Spec §9.6）。
/// </summary>
public sealed class MdBomSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_bom";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("parent_material_id", "父件物料", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("bom_version", "BOM版本", "string", Length: 32, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("effective_date", "生效日期", "date", Control: "date", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("effective_to", "失效日期", "date", Control: "date", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("is_default", "默认版本", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 500, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> LineFieldList =
    [
        new("child_material_id", "子件物料", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: false),
        new("qty", "单位用量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: true, Required: true, Unique: false, Filterable: false, Sortable: false),
        new("uom_id", "计量单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: false, Sortable: false),
        new("scrap_rate", "损耗率", "decimal", Precision: 8, Scale: 4, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("issue_mode", "发料方式", "string", Length: 16, Control: "select", Editable: true, Required: true, Unique: false, Filterable: false, Sortable: false),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemDetailDescriptor> DetailTableList =
    [
        new("lines", "子件明细", "md_bom_line", LineFieldList)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal)
        {
            ["lines"] = LineFieldList
        };

    public string Code => SourceCode;
    public string Name => "物料清单";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_bom";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => DetailTableList;
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => DetailFieldMap;
    public IReadOnlyList<string> AllowedActions => ProdQualityWriterHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields { get; } = ["doc_status"];
    public IReadOnlyList<string> FilterableFields { get; } = ["parent_material_id", "bom_version", "doc_status", "effective_date", "effective_to", "is_default", "status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["parent_material_id", "bom_version", "doc_status", "effective_date", "effective_to", "status", "created_at", "updated_at"];
}

/// <summary>
/// <c>md_bom</c> 物料清单系统表写入适配器（保存/启用前执行 DFS 环路检测与单启用版本互斥校验，Spec §9.6）。
/// </summary>
public sealed class MdBomSystemPageWriter(
    IBomQueryService bomQueryService,
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null) : ISystemPageWriter
{
    public string SourceCode => MdBomSystemPageSource.SourceCode;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var parentMaterialId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "parent_material_id") ?? 0L;
        if (parentMaterialId <= 0)
            throw new BizException("BOM 必须选择有效的父件物料", 422, 422);

        var bomVersion = ProdQualityWriterHelper.ReadString(context.HeaderValues, "bom_version")?.Trim();
        if (string.IsNullOrWhiteSpace(bomVersion))
            throw new BizException("BOM 版本不能为空", 422, 422);

        MdBom? existing = null;
        HashSet<long> existingChildMaterialIds = [];
        HashSet<long> existingUomIds = [];

        if (context.IsUpdate)
        {
            existing = await context.Db.Queryable<MdBom>()
                .Where(b => b.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 不存在", 404, 404);

            if (MesMasterDocStatus.IsReadOnly(existing.DocStatus))
                throw new BizException($"BOM 版本 '{existing.BomVersion}' 已审核或已失效，禁止直接修改", 422, 422);

            var existingLines = await context.Db.Queryable<MdBomLine>()
                .Where(l => l.HeaderId == existing.Id)
                .ToListAsync(ct);

            existingChildMaterialIds = existingLines.Select(l => l.ChildMaterialId).ToHashSet();
            existingUomIds = existingLines.Select(l => l.UomId).ToHashSet();
        }

        var effectiveDateCheck = (ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_date")
                                  ?? existing?.EffectiveDate
                                  ?? DateTime.UtcNow).Date;
        var effectiveToCheck = context.HeaderValues.ContainsKey("effective_to")
            ? ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_to")?.Date
            : existing?.EffectiveTo?.Date;
        if (effectiveToCheck.HasValue && effectiveToCheck.Value < effectiveDateCheck)
            throw new BizException("BOM 失效日期不能早于生效日期", 422, 422);

        var parentMaterial = await context.Db.Queryable<MdMaterial>()
            .Where(m => m.Id == parentMaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("BOM 父件物料不存在", 422, 422);

        if ((!context.IsUpdate || existing?.ParentMaterialId != parentMaterialId)
            && parentMaterial.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"父件物料 '{parentMaterial.Code}' 已停用，禁止新单据选择", 422, 422);
        }

        // 同一父件同一版本号不可重复
        var versionDup = await context.Db.Queryable<MdBom>()
            .Where(b => b.ParentMaterialId == parentMaterialId
                        && b.BomVersion == bomVersion
                        && (!context.IsUpdate || b.Id != context.RecordId))
            .AnyAsync(ct);
        if (versionDup)
            throw new BizException($"父件物料 '{parentMaterial.Code}' 的 BOM 版本 '{bomVersion}' 已存在", 422, 422);

        var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(
            context.HeaderValues,
            existing?.Status ?? MasterDataStatus.Enabled);

        if (existing is not null && existing.Status == MasterDataStatus.Enabled && nextStatus == MasterDataStatus.Disabled)
        {
            await referenceGuard.EnsureCanDisableAsync(SourceCode, existing.Id, ct);
        }

        // 同一父件同一时间只允许 1 个有效启用版本（status == 1）
        if (nextStatus == MasterDataStatus.Enabled)
        {
            await EnsureNoOtherActiveBomAsync(context.Db, parentMaterialId, parentMaterial.Code, context.IsUpdate ? context.RecordId : null, ct);
        }

        // 明细校验与子件物料收集
        var lines = context.DetailRows.TryGetValue("lines", out var detailRows) ? detailRows : [];
        var childMaterialIds = new List<long>(lines.Count);
        var uomIds = new HashSet<long>();

        for (var i = 0; i < lines.Count; i++)
        {
            var row = lines[i];
            var childId = ProdQualityWriterHelper.ReadLong(row, "child_material_id") ?? 0L;
            if (childId <= 0)
                throw new BizException($"BOM 第 {i + 1} 行必须选择有效子件物料", 422, 422);

            var qty = ProdQualityWriterHelper.ReadDecimal(row, "qty");
            if (!qty.HasValue || qty.Value <= 0m)
                throw new BizException($"BOM 第 {i + 1} 行单位用量必须大于 0", 422, 422);

            var uomId = ProdQualityWriterHelper.ReadLong(row, "uom_id") ?? 0L;
            if (uomId <= 0)
                throw new BizException($"BOM 第 {i + 1} 行必须选择有效计量单位", 422, 422);

            var scrapRate = ProdQualityWriterHelper.ReadDecimal(row, "scrap_rate") ?? 0m;
            if (scrapRate < 0m)
                throw new BizException($"BOM 第 {i + 1} 行损耗率不能为负数", 422, 422);

            var issueMode = ProdQualityWriterHelper.ReadString(row, "issue_mode")?.Trim();
            if (!string.IsNullOrEmpty(issueMode) && !BomIssueModes.IsValid(issueMode))
                throw new BizException($"BOM 第 {i + 1} 行发料方式 '{issueMode}' 无效，必须为 pick 或 backflush", 422, 422);

            childMaterialIds.Add(childId);
            uomIds.Add(uomId);
        }

        var distinctChildIds = childMaterialIds.Distinct().ToList();
        if (distinctChildIds.Count > 0)
        {
            var childMaterials = (await context.Db.Queryable<MdMaterial>()
                    .Where(m => distinctChildIds.Contains(m.Id))
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

            foreach (var cid in distinctChildIds)
            {
                if (!childMaterials.TryGetValue(cid, out var childMat))
                    throw new BizException($"BOM 子件物料(ID={cid})不存在", 422, 422);

                if (!existingChildMaterialIds.Contains(cid) && childMat.Status != MasterDataStatus.Enabled)
                    throw new BizException($"子件物料 '{childMat.Code}' 已停用，禁止新单据选择", 422, 422);
            }
        }

        if (uomIds.Count > 0)
        {
            var uoms = (await context.Db.Queryable<MdUom>()
                    .Where(u => uomIds.Contains(u.Id))
                    .ToListAsync(ct))
                .ToDictionary(u => u.Id);

            foreach (var uid in uomIds)
            {
                if (!uoms.TryGetValue(uid, out var uom))
                    throw new BizException($"BOM 明细计量单位(ID={uid})不存在", 422, 422);

                if (!existingUomIds.Contains(uid) && uom.Status != MasterDataStatus.Enabled)
                    throw new BizException($"计量单位 '{uom.Code}' 已停用，禁止新单据选择", 422, 422);
            }
        }

        // 保存前调用 IBomQueryService 检测直接与间接父子环路（存在环路返回 422）
        await bomQueryService.ValidateBomNoCycleAsync(parentMaterialId, distinctChildIds, ct);
    }

    public async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var now = DateTime.UtcNow;
        var orgId = ProdQualityWriterHelper.ResolveOrgId(context, currentUser);
        var parentMaterialId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "parent_material_id")!.Value;
        var bomVersion = ProdQualityWriterHelper.ReadString(context.HeaderValues, "bom_version")!.Trim();
        var remark = ProdQualityWriterHelper.ReadString(context.HeaderValues, "remark")?.Trim();
        var lines = context.DetailRows.TryGetValue("lines", out var detailRows) ? detailRows : [];

        long headerId;
        if (!context.IsUpdate)
        {
            headerId = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var effectiveDate = (ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_date") ?? now).Date;
            var effectiveTo = ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_to")?.Date;
            var isDefault = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_default", false);
            var header = new MdBom
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = orgId,
                ParentMaterialId = parentMaterialId,
                BomVersion = bomVersion,
                DocStatus = MesMasterDocStatus.Draft,
                EffectiveDate = effectiveDate,
                EffectiveTo = effectiveTo,
                IsDefault = isDefault,
                Status = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, MasterDataStatus.Enabled),
                Remark = remark,
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            };
            await db.Insertable(header).ExecuteCommandAsync(ct);
        }
        else
        {
            headerId = context.RecordId;
            var existing = await db.Queryable<MdBom>()
                .Where(b => b.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 不存在", 404, 404);

            ProdQualityWriterHelper.EnsureVersionMatch(existing.Version, context.ExpectedVersion);

            var effectiveDate = (ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_date") ?? existing.EffectiveDate).Date;
            var effectiveTo = context.HeaderValues.ContainsKey("effective_to")
                ? ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_to")?.Date
                : existing.EffectiveTo;
            var isDefault = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_default", existing.IsDefault);
            var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
            var prevVersion = existing.Version;
            var nextVersion = prevVersion + 1;

            var affected = await db.Updateable<MdBom>()
                .SetColumns(b => b.ParentMaterialId == parentMaterialId)
                .SetColumns(b => b.BomVersion == bomVersion)
                .SetColumns(b => b.EffectiveDate == effectiveDate)
                .SetColumns(b => b.EffectiveTo == effectiveTo)
                .SetColumns(b => b.IsDefault == isDefault)
                .SetColumns(b => b.Status == nextStatus)
                .SetColumns(b => b.Remark == remark)
                .SetColumns(b => b.Version == nextVersion)
                .SetColumns(b => b.UpdatedBy == context.UserId)
                .SetColumns(b => b.UpdatedAt == now)
                .Where(b => b.Id == headerId && b.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);

            await db.SoftDeleteAsync<MdBomLine>(l => l.HeaderId == headerId, context.UserId);
        }

        var lineEntities = BuildLineEntities(headerId, context, orgId, lines, now);
        if (lineEntities.Count > 0)
        {
            await db.Insertable(lineEntities).ExecuteCommandAsync(ct);
        }

        return headerId;
    }

    public async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
            return;

        var rows = await context.Db.Queryable<MdBom>()
            .Where(b => context.Ids.Contains(b.Id))
            .ToListAsync(ct);

        if (rows.Count != context.Ids.Count)
            throw new BizException("部分 BOM 不存在或无权删除", 404, 404);

        foreach (var row in rows)
        {
            if (MesMasterDocStatus.IsReadOnly(row.DocStatus))
                throw new BizException($"BOM 版本 '{row.BomVersion}' 已审核或已失效，禁止删除", 422, 422);
        }

        foreach (var id in context.Ids)
        {
            await referenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }

        await context.Db.SoftDeleteAsync<MdBomSubstitute>(s => context.Ids.Contains(s.BomId), context.UserId);
        await context.Db.SoftDeleteAsync<MdBomLine>(l => context.Ids.Contains(l.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdBom>(b => context.Ids.Contains(b.Id), context.UserId);
    }

    public Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
        => throw new BizException("BOM 主数据不支持单据审核流转，请使用启用/停用维护", 422, 422);

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ProdQualityWriterHelper.ExecuteStandardEnableDisableAsync<MdBom>(
            context,
            referenceGuard,
            SourceCode,
            "物料清单",
            x => x.Status,
            (x, s) => x.Status = s,
            x => x.Version,
            (x, v) => x.Version = v,
            beforeEnableAsync: async (bom, token) =>
            {
                var mat = await context.Db.Queryable<MdMaterial>()
                    .Where(m => m.Id == bom.ParentMaterialId)
                    .FirstAsync(token);
                await EnsureNoOtherActiveBomAsync(
                    context.Db,
                    bom.ParentMaterialId,
                    mat?.Code ?? bom.ParentMaterialId.ToString(),
                    bom.Id,
                    token);
                await bomQueryService.ValidateBomByIdNoCycleAsync(bom.Id, token);
            },
            ct: ct);
    }

    private static async Task EnsureNoOtherActiveBomAsync(
        ISqlSugarClient db,
        long parentMaterialId,
        string parentMaterialCode,
        long? excludeBomId,
        CancellationToken ct)
    {
        var query = db.Queryable<MdBom>()
            .Where(b => b.ParentMaterialId == parentMaterialId && b.Status == MasterDataStatus.Enabled);

        if (excludeBomId.HasValue && excludeBomId.Value > 0)
        {
            query = query.Where(b => b.Id != excludeBomId.Value);
        }

        var conflict = await query.FirstAsync(ct);
        if (conflict is not null)
        {
            throw new BizException(
                $"父件物料 '{parentMaterialCode}' 已存在启用中的 BOM 版本 '{conflict.BomVersion}'，同一父件同一时间只允许 1 个有效启用版本",
                422,
                422);
        }
    }

    private static List<MdBomLine> BuildLineEntities(
        long headerId,
        SystemWriteContext context,
        long orgId,
        List<Dictionary<string, object?>> lines,
        DateTime now)
    {
        var result = new List<MdBomLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var row = lines[i];
            var rawIssueMode = ProdQualityWriterHelper.ReadString(row, "issue_mode")?.Trim();
            var issueMode = string.IsNullOrWhiteSpace(rawIssueMode)
                ? BomIssueModes.Pick
                : rawIssueMode.ToLowerInvariant();

            result.Add(new MdBomLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                OrgId = orgId,
                HeaderId = headerId,
                Sort = i + 1,
                ChildMaterialId = ProdQualityWriterHelper.ReadLong(row, "child_material_id") ?? 0L,
                Qty = Math.Round(ProdQualityWriterHelper.ReadDecimal(row, "qty") ?? 0m, 6, MidpointRounding.AwayFromZero),
                UomId = ProdQualityWriterHelper.ReadLong(row, "uom_id") ?? 0L,
                ScrapRate = Math.Round(ProdQualityWriterHelper.ReadDecimal(row, "scrap_rate") ?? 0m, 4, MidpointRounding.AwayFromZero),
                IssueMode = issueMode,
                Remark = ProdQualityWriterHelper.ReadString(row, "remark")?.Trim(),
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            });
        }
        return result;
    }
}
