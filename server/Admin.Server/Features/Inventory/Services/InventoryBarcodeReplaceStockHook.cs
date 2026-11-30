using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Entities;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 换码库存联动钩子实现（Spec §10.4）：
/// 条码换码时同步更新未关闭在途记录 <c>inv_in_transit.barcode_ids_json</c> 中的旧条码 ID 为新条码 ID，
/// 不改动不可变的 <c>inv_balance</c> / <c>inv_ledger</c> 账目；若无匹配在途记录则无损返回。
/// </summary>
public sealed class InventoryBarcodeReplaceStockHook(ISqlSugarClient db) : IBarcodeReplaceStockHook
{
    public async Task OnBarcodeReplacedAsync(BarcodeReplaceContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!db.DbMaintenance.IsAnyTable("inv_in_transit", false))
        {
            return;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var candidates = await db.Queryable<InvInTransit>()
                .Where(t => t.TenantId == context.TenantId
                         && (t.Status == InventoryInTransitStatuses.Open || t.Status == InventoryInTransitStatuses.Partial)
                         && t.BarcodeIdsJson != null
                         && t.BarcodeIdsJson != string.Empty)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            foreach (var transit in candidates)
            {
                if (string.IsNullOrWhiteSpace(transit.BarcodeIdsJson))
                {
                    continue;
                }

                List<long>? ids;
                try
                {
                    ids = JsonSerializer.Deserialize<List<long>>(transit.BarcodeIdsJson, AdminJsonOptions.Default);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (ids is null || ids.Count == 0)
                {
                    continue;
                }

                var changed = false;
                for (var i = 0; i < ids.Count; i++)
                {
                    if (ids[i] == context.OldBarcodeId)
                    {
                        ids[i] = context.NewBarcodeId;
                        changed = true;
                    }
                }

                if (!changed)
                {
                    continue;
                }

                transit.BarcodeIdsJson = JsonSerializer.Serialize(ids, AdminJsonOptions.Default);
                transit.UpdatedBy = context.OperatorId;
                transit.UpdatedAt = context.OccurredAt;

                await db.Updateable(transit)
                    .UpdateColumns(t => new { t.BarcodeIdsJson, t.UpdatedBy, t.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }
    }
}
