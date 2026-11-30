using System.Globalization;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using SqlSugar;

namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// <c>demo_order</c> 示例系统单据领域写入适配器（在调用方事务内执行）。
/// </summary>
public sealed class DemoOrderSystemPageWriter : ISystemPageWriter
{
    public string SourceCode => DemoOrderSystemPageSource.SourceCode;

    public Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var customerName = ReadString(context.HeaderValues, "customer_name");
        if (string.IsNullOrWhiteSpace(customerName))
        {
            throw new BizException("客户名称不能为空", 422, 422);
        }

        if (!context.DetailRows.TryGetValue("lines", out var lines) || lines.Count == 0)
        {
            throw new BizException("示例订单至少需要一条明细", 422, 422);
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var itemName = ReadString(line, "item_name");
            if (string.IsNullOrWhiteSpace(itemName))
            {
                throw new BizException($"第 {i + 1} 行品名不能为空", 422, 422);
            }

            var qty = ReadDecimal(line, "qty");
            if (!qty.HasValue || qty.Value <= 0m)
            {
                throw new BizException($"第 {i + 1} 行数量必须大于 0", 422, 422);
            }

            var unitPrice = ReadDecimal(line, "unit_price") ?? 0m;
            if (unitPrice < 0m)
            {
                throw new BizException($"第 {i + 1} 行单价不能为负数", 422, 422);
            }
        }

        return Task.CompletedTask;
    }

    public async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var now = DateTime.UtcNow;
        var customerName = ReadString(context.HeaderValues, "customer_name")!.Trim();
        var remark = ReadString(context.HeaderValues, "remark");
        var requestedOrderNo = ReadString(context.HeaderValues, "order_no")?.Trim();
        var lines = context.DetailRows.TryGetValue("lines", out var detailList) ? detailList : [];

        long headerId;
        if (!context.IsUpdate)
        {
            headerId = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var orderNo = string.IsNullOrWhiteSpace(requestedOrderNo)
                ? $"DO{now:yyyyMMddHHmmss}{Random.Shared.Next(100, 999)}"
                : requestedOrderNo;

            var header = new SysDemoOrder
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                OrderNo = orderNo,
                CustomerName = customerName,
                Remark = remark,
                DocStatus = 0,
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            };

            await db.Insertable(header).ExecuteCommandAsync(ct);

            var lineEntities = BuildNewLineEntities(headerId, context, lines, now);
            if (lineEntities.Count > 0)
            {
                await db.Insertable(lineEntities).ExecuteCommandAsync(ct);
            }
        }
        else
        {
            headerId = context.RecordId;
            var existing = await db.Queryable<SysDemoOrder>()
                .Where(o => o.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("示例订单不存在", 404, 404);

            if (existing.DocStatus != 0)
            {
                throw new BizException("当前示例订单已确认或已审核，禁止编辑", 422, 422);
            }

            if (context.ExpectedVersion.HasValue && existing.Version != context.ExpectedVersion.Value)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }

            existing.CustomerName = customerName;
            existing.Remark = remark;
            if (!string.IsNullOrWhiteSpace(requestedOrderNo))
            {
                existing.OrderNo = requestedOrderNo;
            }
            existing.Version += 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable<SysDemoOrder>()
                .SetColumns(o => o.OrderNo == existing.OrderNo)
                .SetColumns(o => o.CustomerName == existing.CustomerName)
                .SetColumns(o => o.Remark == existing.Remark)
                .SetColumns(o => o.Version == existing.Version)
                .SetColumns(o => o.UpdatedBy == existing.UpdatedBy)
                .SetColumns(o => o.UpdatedAt == existing.UpdatedAt)
                .Where(o => o.Id == headerId && o.Version == (existing.Version - 1))
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }

            await db.SoftDeleteAsync<SysDemoOrderLine>(l => l.HeaderId == headerId, context.UserId);
            var lineEntities = BuildNewLineEntities(headerId, context, lines, now);
            if (lineEntities.Count > 0)
            {
                await db.Insertable(lineEntities).ExecuteCommandAsync(ct);
            }
        }

        return headerId;
    }

    public async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var orders = await context.Db.Queryable<SysDemoOrder>()
            .Where(o => context.Ids.Contains(o.Id))
            .ToListAsync(ct);

        if (orders.Count != context.Ids.Count)
        {
            throw new BizException("部分示例订单不存在或无权删除", 404, 404);
        }

        if (orders.Any(o => o.DocStatus != 0))
        {
            throw new BizException("仅待确认状态的示例订单允许删除", 422, 422);
        }

        await context.Db.SoftDeleteAsync<SysDemoOrderLine>(l => context.Ids.Contains(l.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<SysDemoOrder>(o => context.Ids.Contains(o.Id), context.UserId);
    }

    public async Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var action = context.Action.Trim().ToLowerInvariant();
        var orders = await context.Db.Queryable<SysDemoOrder>()
            .Where(o => context.Ids.Contains(o.Id))
            .ToListAsync(ct);

        if (orders.Count != context.Ids.Count)
        {
            throw new BizException("部分示例订单不存在", 404, 404);
        }

        foreach (var order in orders)
        {
            var nextStatus = action switch
            {
                "confirm" when order.DocStatus == 0 => 1,
                "unconfirm" when order.DocStatus == 1 => 0,
                "reject" when order.DocStatus == 1 => 0,
                "audit" when order.DocStatus == 1 => 2,
                "unaudit" when order.DocStatus == 2 => 1,
                "close" when order.DocStatus == 2 => 3,
                "reopen" when order.DocStatus == 3 => 2,
                _ => throw new BizException($"示例订单 '{order.OrderNo}' 当前状态不允许执行 '{context.Action}'", 422, 422)
            };

            order.DocStatus = nextStatus;
            order.Version += 1;
            order.UpdatedBy = context.UserId;
            order.UpdatedAt = now;

            switch (action)
            {
                case "confirm":
                    order.ConfirmedBy = context.UserId;
                    order.ConfirmedAt = now;
                    break;
                case "unconfirm":
                case "reject":
                    order.ConfirmedBy = null;
                    order.ConfirmedAt = null;
                    break;
                case "audit":
                    order.AuditedBy = context.UserId;
                    order.AuditedAt = now;
                    break;
                case "unaudit":
                    order.AuditedBy = null;
                    order.AuditedAt = null;
                    break;
                case "close":
                    order.ClosedBy = context.UserId;
                    order.ClosedAt = now;
                    break;
                case "reopen":
                    order.ClosedBy = null;
                    order.ClosedAt = null;
                    break;
            }

            await context.Db.Updateable(order)
                .UpdateColumns(o => new
                {
                    o.DocStatus,
                    o.Version,
                    o.ConfirmedBy,
                    o.ConfirmedAt,
                    o.AuditedBy,
                    o.AuditedAt,
                    o.ClosedBy,
                    o.ClosedAt,
                    o.UpdatedBy,
                    o.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }
    }

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        throw new BizException($"示例订单数据源不支持自定义操作 '{context.ActionCode}'", 400, 400);
    }

    private static List<SysDemoOrderLine> BuildNewLineEntities(
        long headerId,
        SystemWriteContext context,
        List<Dictionary<string, object?>> lines,
        DateTime now)
    {
        var result = new List<SysDemoOrderLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var row = lines[i];
            var qty = ReadDecimal(row, "qty") ?? 0m;
            var unitPrice = ReadDecimal(row, "unit_price") ?? 0m;
            var amount = Math.Round(qty * unitPrice, 2, MidpointRounding.AwayFromZero);
            row["amount"] = amount;

            result.Add(new SysDemoOrderLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                HeaderId = headerId,
                Sort = i + 1,
                ItemName = ReadString(row, "item_name")!.Trim(),
                Qty = qty,
                UnitPrice = unitPrice,
                Amount = amount,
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

    private static string? ReadString(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
        {
            return null;
        }

        return val switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            _ => Convert.ToString(val, CultureInfo.InvariantCulture)
        };
    }

    private static decimal? ReadDecimal(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
        {
            return null;
        }

        return val switch
        {
            decimal d => d,
            int i => i,
            long l => l,
            double dbl => Convert.ToDecimal(dbl, CultureInfo.InvariantCulture),
            float flt => Convert.ToDecimal(flt, CultureInfo.InvariantCulture),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDecimal(out var dec) => dec,
            JsonElement { ValueKind: JsonValueKind.String } je
                when decimal.TryParse(je.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
            string s when decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }
}
