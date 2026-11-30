using Admin.Framework.Auth;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;

namespace Admin.Server.Features.Documents.Gates;

/// <summary>
/// 门禁：单据至少包含 1 条明细且数量均大于 0（<c>gate.lines_not_empty</c>）。
/// </summary>
public sealed class LinesNotEmptyGate : IDocumentGate
{
    public string Code => DocumentGateCodes.LinesNotEmpty;

    public Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        if (context.Document.Lines.Count == 0)
        {
            throw new BizException("单据明细行不能为空，请至少添加一条明细", 422, 422);
        }

        for (var i = 0; i < context.Document.Lines.Count; i++)
        {
            var line = context.Document.Lines[i];
            if (line.Qty <= 0m)
            {
                throw new BizException($"第 {i + 1} 行数量必须大于 0", 422, 422);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 门禁：校验单据明细涉及的物料存在且处于启用状态（<c>gate.material_enabled</c>）。
/// </summary>
public sealed class MaterialEnabledGate : IDocumentGate
{
    public string Code => DocumentGateCodes.MaterialEnabled;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var map = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, context.Document, context.TargetLine, ct);

        for (var i = 0; i < context.Document.Lines.Count; i++)
        {
            var line = context.Document.Lines[i];
            if (line.MaterialId <= 0)
            {
                throw new BizException($"第 {i + 1} 行必须指定有效的物料", 422, 422);
            }

            if (!map.TryGetValue(line.MaterialId, out var mat))
            {
                throw new BizException($"第 {i + 1} 行物料（ID: {line.MaterialId}）不存在", 422, 422);
            }

            if (mat.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"第 {i + 1} 行物料「{mat.Code}」已停用，不允许继续操作", 422, 422);
            }
        }

        if (context.Stage == DocGateStage.Scan && context.ScanResult?.Material is { } scannedMat)
        {
            if (scannedMat.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"扫码物料「{scannedMat.Code}」已停用，不允许操作", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁：批号管控物料必须填写批号（<c>gate.lot_required</c>）。
/// </summary>
public sealed class LotRequiredGate : IDocumentGate
{
    public string Code => DocumentGateCodes.LotRequired;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var map = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, context.Document, context.TargetLine, ct);

        if (context.Stage == DocGateStage.Scan)
        {
            var lineForScan = context.TargetLine;
            if (lineForScan is not null
                && map.TryGetValue(lineForScan.MaterialId, out var scanMat)
                && string.Equals(scanMat.ControlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase))
            {
                if (context.ScanResult?.Barcode is { } bc && string.IsNullOrWhiteSpace(bc.LotNo))
                {
                    throw new BizException($"物料「{scanMat.Code}」为批号管控物料，扫入条码「{bc.Code}」缺少批号", 422, 422);
                }
            }
            return;
        }

        for (var i = 0; i < context.Document.Lines.Count; i++)
        {
            var line = context.Document.Lines[i];
            if (!map.TryGetValue(line.MaterialId, out var mat))
            {
                continue;
            }

            if (string.Equals(mat.ControlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(line.LotNo))
            {
                throw new BizException($"第 {i + 1} 行物料「{mat.Code}」为批号管控物料，必须填写批号", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁：校验仓库与库位存在、启用且库位归属对应仓库（<c>gate.location_belongs_to_warehouse</c>）。
/// </summary>
public sealed class LocationBelongsToWarehouseGate : IDocumentGate
{
    public string Code => DocumentGateCodes.LocationBelongsToWarehouse;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var whIds = new HashSet<long>();
        var locIds = new HashSet<long>();

        if (doc.WarehouseId is > 0) whIds.Add(doc.WarehouseId.Value);
        if (doc.ToWarehouseId is > 0) whIds.Add(doc.ToWarehouseId.Value);

        foreach (var line in doc.Lines)
        {
            if (line.WarehouseId is > 0) whIds.Add(line.WarehouseId.Value);
            if (line.ToWarehouseId is > 0) whIds.Add(line.ToWarehouseId.Value);
            if (line.LocationId is > 0) locIds.Add(line.LocationId.Value);
            if (line.ToLocationId is > 0) locIds.Add(line.ToLocationId.Value);
        }

        var whMap = whIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await context.Db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var locMap = locIds.Count == 0
            ? new Dictionary<long, MdLocation>()
            : (await context.Db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;

            var srcWhId = line.WarehouseId ?? doc.WarehouseId;
            ValidatePair(rowNo, "源", srcWhId, line.LocationId, whMap, locMap);

            var dstWhId = line.ToWarehouseId ?? doc.ToWarehouseId;
            if (dstWhId is > 0 || line.ToLocationId is > 0)
            {
                var effectiveDstWhId = dstWhId ?? srcWhId;
                ValidatePair(rowNo, "目标", effectiveDstWhId, line.ToLocationId, whMap, locMap);
            }
        }
    }

    private static void ValidatePair(
        int rowNo,
        string prefix,
        long? warehouseId,
        long? locationId,
        IReadOnlyDictionary<long, MdWarehouse> whMap,
        IReadOnlyDictionary<long, MdLocation> locMap)
    {
        if (warehouseId is > 0)
        {
            if (!whMap.TryGetValue(warehouseId.Value, out var wh))
            {
                throw new BizException($"第 {rowNo} 行{prefix}仓库不存在", 422, 422);
            }
            if (wh.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"第 {rowNo} 行{prefix}仓库「{wh.Code}」已停用", 422, 422);
            }
        }

        if (locationId is > 0)
        {
            if (warehouseId is not > 0)
            {
                throw new BizException($"第 {rowNo} 行指定{prefix}库位时必须先选择{prefix}仓库", 422, 422);
            }

            if (!locMap.TryGetValue(locationId.Value, out var loc))
            {
                throw new BizException($"第 {rowNo} 行{prefix}库位不存在", 422, 422);
            }

            if (loc.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"第 {rowNo} 行{prefix}库位「{loc.Code}」已停用", 422, 422);
            }

            if (loc.WarehouseId != warehouseId.Value)
            {
                throw new BizException($"第 {rowNo} 行{prefix}库位「{loc.Code}」不属于所选{prefix}仓库", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁：同仓移库校验起点仓库与目标仓库一致，严禁跨仓移库（<c>gate.same_warehouse_only</c>）。
/// </summary>
public sealed class SameWarehouseOnlyGate : IDocumentGate
{
    public string Code => DocumentGateCodes.SameWarehouseOnly;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var toLocIds = doc.Lines
            .Where(l => l.ToLocationId is > 0)
            .Select(l => l.ToLocationId!.Value)
            .Distinct()
            .ToList();

        var toLocMap = toLocIds.Count == 0
            ? new Dictionary<long, MdLocation>()
            : (await context.Db.Queryable<MdLocation>().Where(l => toLocIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var fromWh = line.WarehouseId ?? doc.WarehouseId;
            var toWh = line.ToWarehouseId ?? doc.ToWarehouseId;

            if (fromWh is > 0 && toWh is > 0 && fromWh.Value != toWh.Value)
            {
                throw new BizException($"第 {i + 1} 行同仓移库不允许跨仓库执行，跨仓请使用仓间调拨", 422, 422);
            }

            if (fromWh is > 0 && line.ToLocationId is > 0 && toLocMap.TryGetValue(line.ToLocationId.Value, out var toLoc))
            {
                if (toLoc.WarehouseId != fromWh.Value)
                {
                    throw new BizException($"第 {i + 1} 行目标库位「{toLoc.Code}」不属于起点仓库，不允许跨仓移库", 422, 422);
                }
            }
        }
    }
}

/// <summary>
/// 门禁：仓间调拨校验调出仓库与调入仓库不能相同（<c>gate.diff_warehouse_required</c>）。
/// </summary>
public sealed class DiffWarehouseRequiredGate : IDocumentGate
{
    public string Code => DocumentGateCodes.DiffWarehouseRequired;

    public Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var fromWh = line.WarehouseId ?? doc.WarehouseId;
            var toWh = line.ToWarehouseId ?? doc.ToWarehouseId;

            if (fromWh is not > 0 || toWh is not > 0)
            {
                throw new BizException($"第 {i + 1} 行仓间调拨必须指定调出仓库与调入仓库", 422, 422);
            }

            if (fromWh.Value == toWh.Value)
            {
                throw new BizException($"第 {i + 1} 行仓间调拨的调出仓库与调入仓库不能相同", 422, 422);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 门禁：校验数量符合计量单位 <see cref="MdUom.Precision"/> 小数精度（<c>gate.uom_precision</c>）。
/// </summary>
public sealed class UomPrecisionGate : IDocumentGate
{
    public string Code => DocumentGateCodes.UomPrecision;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var matMap = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, context.Document, null, ct);

        var uomIds = new HashSet<long>();
        foreach (var line in context.Document.Lines)
        {
            if (line.UomId is > 0)
            {
                uomIds.Add(line.UomId.Value);
            }
            else if (matMap.TryGetValue(line.MaterialId, out var mat) && mat.StockUomId > 0)
            {
                uomIds.Add(mat.StockUomId);
            }
        }

        var uomMap = uomIds.Count == 0
            ? new Dictionary<long, MdUom>()
            : (await context.Db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).ToListAsync(ct))
                .ToDictionary(u => u.Id);

        for (var i = 0; i < context.Document.Lines.Count; i++)
        {
            var line = context.Document.Lines[i];
            matMap.TryGetValue(line.MaterialId, out var mat);
            var effectiveUomId = line.UomId is > 0 ? line.UomId.Value : (mat?.StockUomId ?? 0);

            if (effectiveUomId <= 0 || !uomMap.TryGetValue(effectiveUomId, out var uom))
            {
                throw new BizException($"第 {i + 1} 行计量单位不存在", 422, 422);
            }

            if (Math.Round(line.Qty, uom.Precision, MidpointRounding.AwayFromZero) != line.Qty)
            {
                throw new BizException(
                    $"第 {i + 1} 行数量 {DocumentGateHelper.FormatQty(line.Qty)} 超出计量单位「{uom.Name}」精度（{uom.Precision} 位小数）",
                    422,
                    422);
            }

            if (mat is not null
                && string.Equals(mat.ControlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
                && effectiveUomId == mat.StockUomId
                && decimal.Truncate(line.Qty) != line.Qty)
            {
                throw new BizException($"第 {i + 1} 行单品管控物料「{mat.Code}」数量必须为整数", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁：当单据标为无源（<c>NoSource</c>）时检查独立终审权限 <c>lc:{docType}:action:audit_no_source</c>（<c>gate.no_source_permission</c>）。
/// </summary>
public sealed class NoSourcePermissionGate(
    IPermissionProvider permissionProvider,
    ICurrentUser? currentUser = null) : IDocumentGate
{
    public string Code => DocumentGateCodes.NoSourcePermission;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        if (!context.Document.NoSource)
        {
            return;
        }

        if (currentUser?.IsSuperAdmin == true)
        {
            return;
        }

        var requiredPerm = $"lc:{context.Definition.Code}:action:audit_no_source";
        if (context.UserId <= 0)
        {
            throw new BizException($"无源单据需要独立权限 {requiredPerm}", 403, 403);
        }

        var perms = await permissionProvider.GetPermissionsAsync(context.UserId, context.TenantId, ct);
        if (!perms.Contains(requiredPerm, StringComparer.OrdinalIgnoreCase))
        {
            throw new BizException($"无源单据终审或执行需要独立权限 {requiredPerm}", 403, 403);
        }
    }
}
