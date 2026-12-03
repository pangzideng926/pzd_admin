using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Tenancy;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using SqlSugar;

namespace Admin.Server.Features.Dashboard;

public interface IDashboardService
{
    Task<DashboardOverviewDto> GetOverviewAsync(int days = 7, CancellationToken ct = default);
}

public sealed class DashboardService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider,
    ITaskService taskService,
    IParamResolver paramResolver,
    IDataScopeContext? dataScopeContext = null) : IDashboardService
{
    private delegate bool AnyPermissionPredicate(params string[] codes);
    private const int DefaultExpiryWarnDays = 30;
    private const int InTransitOverdueDays = 3;
    private const int MaxAlertItems = 20;
    private const int MaxTodoPreviewItems = 5;

    private static readonly IReadOnlyDictionary<string, string> ChangeTypeNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [InventoryChangeTypes.PurchaseInbound] = "采购入库",
            [InventoryChangeTypes.TempReceiveInbound] = "暂收入库",
            [InventoryChangeTypes.InspectInbound] = "检验入库",
            [InventoryChangeTypes.PurchaseReturnOutbound] = "采购退货",
            [InventoryChangeTypes.SalesOutbound] = "销售出库",
            [InventoryChangeTypes.SalesReturnInbound] = "销售退货",
            [InventoryChangeTypes.OtherInbound] = "其他入库",
            [InventoryChangeTypes.OtherOutbound] = "其他出库",
            [InventoryChangeTypes.ScrapOutbound] = "报废出库",
            [InventoryChangeTypes.ScrapTransferIn] = "报废转入",
            [InventoryChangeTypes.MoveOut] = "移库调出",
            [InventoryChangeTypes.MoveIn] = "移库调入",
            [InventoryChangeTypes.TransferOut] = "调拨出库",
            [InventoryChangeTypes.TransferIn] = "调拨入库",
            [InventoryChangeTypes.StocktakeGain] = "盘盈入库",
            [InventoryChangeTypes.StocktakeLoss] = "盘亏出库",
            [InventoryChangeTypes.OpeningInbound] = "期初入库"
        };

    public async Task<DashboardOverviewDto> GetOverviewAsync(int days = 7, CancellationToken ct = default)
    {
        var normalizedDays = Math.Clamp(days, 1, 90);
        var userId = currentUser.UserId ?? 0;
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var isAdmin = currentUser.IsSuperAdmin || currentUser.IsTenantAdmin;
        var perms = isAdmin
            ? null
            : await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);

        bool HasPerm(string code) => isAdmin || (perms != null && perms.Contains(code));
        bool HasAnyPerm(params string[] codes) => isAdmin || (perms != null && codes.Any(perms.Contains));

        var roleNames = await ResolveRoleNamesAsync(userId, ct);
        var roleSummary = BuildRoleSummary(roleNames);

        var warnDays = await ResolveExpiryWarnDaysAsync(ct);
        var today = DateTime.Now.Date;
        var utcNow = DateTime.UtcNow;

        var myTaskCountTask = taskService.GetMyCountAsync(ct);
        var myTasksPageTask = taskService.GetPageAsync(new TaskPageQuery
        {
            Scope = "my",
            Page = 1,
            PageSize = 20
        }, ct);

        await Task.WhenAll(myTaskCountTask, myTasksPageTask);
        var myTaskCount = myTaskCountTask.Result;
        var myTasks = myTasksPageTask.Result.Items ?? [];

        var todos = await BuildTodosAsync(HasPerm, HasAnyPerm, myTaskCount, myTasks, ct);

        var canViewInventoryAlerts = HasPerm("inv:balance:select");
        var lowStockResult = canViewInventoryAlerts
            ? await BuildLowStockAlertsAsync(ct)
            : (Total: 0, Items: (IReadOnlyList<DashboardLowStockItemDto>)[]);

        var expiringResult = canViewInventoryAlerts
            ? await BuildExpiringAlertsAsync(today, warnDays, ct)
            : (Total: 0, ExpiredTotal: 0, Items: (IReadOnlyList<DashboardExpiringItemDto>)[]);

        var overdueResult = await BuildOverdueDocAlertsAsync(HasAnyPerm, myTasks, today, utcNow, ct);

        var canViewReports = HasAnyPerm("inv:ledger:select", "inv:balance:select");
        var reports = canViewReports
            ? await BuildReportsAsync(normalizedDays, today, ct)
            : null;

        return new DashboardOverviewDto
        {
            GeneratedAt = utcNow,
            RoleNames = roleNames,
            RoleSummary = roleSummary,
            ExpiryWarnDays = warnDays,
            Todos = todos,
            CanViewInventoryAlerts = canViewInventoryAlerts,
            CanViewReports = canViewReports,
            LowStockTotal = lowStockResult.Total,
            LowStockAlerts = lowStockResult.Items,
            ExpiringTotal = expiringResult.Total,
            ExpiredTotal = expiringResult.ExpiredTotal,
            ExpiringAlerts = expiringResult.Items,
            OverdueDocTotal = overdueResult.Total,
            OverdueDocAlerts = overdueResult.Items,
            Reports = reports
        };
    }

    private async Task<IReadOnlyList<string>> ResolveRoleNamesAsync(long userId, CancellationToken ct)
    {
        if (userId <= 0)
        {
            return [];
        }

        var roleIds = await db.Queryable<SysUserRole>()
            .Where(ur => !ur.IsDeleted && ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync(ct);

        if (roleIds.Count == 0)
        {
            return [];
        }

        return await db.Queryable<SysRole>()
            .Where(r => !r.IsDeleted && r.Status == 1 && roleIds.Contains(r.Id))
            .OrderBy(r => r.Sort)
            .OrderBy(r => r.Id)
            .Select(r => r.Name)
            .ToListAsync(ct);
    }

    private string BuildRoleSummary(IReadOnlyList<string> roleNames)
    {
        if (currentUser.IsSuperAdmin)
        {
            return roleNames.Count > 0 ? $"平台超级管理员（{string.Join("、", roleNames)}）" : "平台超级管理员";
        }

        if (currentUser.IsTenantAdmin)
        {
            return roleNames.Count > 0 ? $"租户管理员（{string.Join("、", roleNames)}）" : "租户管理员";
        }

        return roleNames.Count > 0 ? string.Join("、", roleNames) : "普通成员";
    }

    private async Task<int> ResolveExpiryWarnDaysAsync(CancellationToken ct)
    {
        try
        {
            var configured = await paramResolver.GetAsync<int>(InventoryParamKeys.ExpiryWarnDays, ct: ct);
            return Math.Clamp(configured > 0 ? configured : DefaultExpiryWarnDays, 1, 3650);
        }
        catch
        {
            return DefaultExpiryWarnDays;
        }
    }

    private async Task<IReadOnlyList<DashboardTodoCardDto>> BuildTodosAsync(
        Func<string, bool> hasPerm,
        AnyPermissionPredicate hasAnyPerm,
        TaskCountDto myTaskCount,
        IReadOnlyList<TaskDto> myTasks,
        CancellationToken ct)
    {
        var cards = new List<DashboardTodoCardDto>();

        if (hasAnyPerm("lc:pur_order:select", "lc:pur_delivery:select", "lc:pur_receive:create", "lc:pur_receipt:create"))
        {
            cards.Add(await BuildPendingReceiveCardAsync(ct));
        }

        var auditCard = await BuildPendingAuditCardAsync(hasPerm, ct);
        if (auditCard != null)
        {
            cards.Add(auditCard);
        }

        if (hasAnyPerm("lc:inv_transfer:select", "lc:inv_transfer:action:confirm_in", "lc:inv_transfer:audit"))
        {
            cards.Add(await BuildPendingTransferInCardAsync(ct));
        }

        if (hasAnyPerm("lc:pur_iqc:select", "lc:pur_iqc:audit", "lc:pur_iqc:update"))
        {
            cards.Add(await BuildPendingIqcCardAsync(ct));
        }

        if (hasAnyPerm(QualityPermissions.ReviewSelect, QualityPermissions.ReviewDispose))
        {
            cards.Add(await BuildPendingMrbCardAsync(ct));
        }

        cards.Add(BuildMyTasksCard(myTaskCount, myTasks));
        return cards;
    }

    private async Task<DashboardTodoCardDto> BuildPendingReceiveCardAsync(CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (hasWhScope && allowedWhIds.Count == 0)
        {
            return new DashboardTodoCardDto
            {
                Key = "pending_receive",
                Title = "待收货",
                Description = "已审核尚未完成收货的采购订单与送货单",
                Count = 0,
                TargetPath = $"/lc/{PurchaseDocTypes.Order}?docStatus=2&progress=0",
                Severity = "normal",
                Items = []
            };
        }

        var openOrders = await db.Queryable<WmsPurOrderHeader>()
            .Where(x => !x.IsDeleted && x.DocStatus == DocStatuses.Audited && x.Progress != DocProgresses.Completed)
            .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.Id, x.DocNo, x.CreatedAt, x.DeliveryDate, x.Progress })
            .ToListAsync(ct);

        var openDeliveries = await db.Queryable<WmsPurDeliveryHeader>()
            .Where(x => !x.IsDeleted && x.DocStatus == DocStatuses.Audited && x.Progress != DocProgresses.Completed)
            .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.Id, x.DocNo, x.CreatedAt, x.DeliveryDate, x.Progress })
            .ToListAsync(ct);

        var items = new List<DashboardTodoItemDto>();
        foreach (var d in openDeliveries.Take(MaxTodoPreviewItems))
        {
            items.Add(new DashboardTodoItemDto
            {
                Id = d.Id,
                DocType = PurchaseDocTypes.Delivery,
                DocTypeName = "采购送货单",
                DocNo = d.DocNo,
                Summary = d.DeliveryDate.HasValue
                    ? $"交货日期 {d.DeliveryDate.Value:yyyy-MM-dd}"
                    : "已审核待收货",
                StatusLabel = d.Progress == DocProgresses.Partial ? "部分收货" : "待收货",
                CreatedAt = d.CreatedAt,
                TargetPath = $"/lc/{PurchaseDocTypes.Delivery}/{d.Id}"
            });
        }

        foreach (var o in openOrders.Take(MaxTodoPreviewItems))
        {
            items.Add(new DashboardTodoItemDto
            {
                Id = o.Id,
                DocType = PurchaseDocTypes.Order,
                DocTypeName = "采购订单",
                DocNo = o.DocNo,
                Summary = o.DeliveryDate.HasValue
                    ? $"交货日期 {o.DeliveryDate.Value:yyyy-MM-dd}"
                    : "已审核待执行",
                StatusLabel = o.Progress == DocProgresses.Partial ? "部分收货" : "待收货",
                CreatedAt = o.CreatedAt,
                TargetPath = $"/lc/{PurchaseDocTypes.Order}/{o.Id}"
            });
        }

        var orderedItems = items.OrderByDescending(x => x.CreatedAt).Take(MaxTodoPreviewItems).ToList();
        var totalCount = openOrders.Count + openDeliveries.Count;
        var targetPath = openDeliveries.Count > 0 && openOrders.Count == 0
            ? $"/lc/{PurchaseDocTypes.Delivery}?docStatus=2&progress=0"
            : $"/lc/{PurchaseDocTypes.Order}?docStatus=2&progress=0";

        return new DashboardTodoCardDto
        {
            Key = "pending_receive",
            Title = "待收货",
            Description = "已审核尚未完成收货的采购订单与送货单",
            Count = totalCount,
            TargetPath = targetPath,
            Severity = totalCount > 0 ? "warning" : "normal",
            Items = orderedItems
        };
    }

    private async Task<DashboardTodoCardDto?> BuildPendingAuditCardAsync(
        Func<string, bool> hasPerm,
        CancellationToken ct)
    {
        var items = new List<DashboardTodoItemDto>();
        var docCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var auditableDocTypes = new List<string>();

        async Task CollectAsync<THeader>(string docType, string docTypeName)
            where THeader : WmsDocumentHeaderBase, new()
        {
            if (!hasPerm($"lc:{docType}:audit"))
            {
                return;
            }

            auditableDocTypes.Add(docType);
            var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
            if (hasWhScope && allowedWhIds.Count == 0)
            {
                return;
            }

            var list = await db.Queryable<THeader>()
                .Where(x => !x.IsDeleted && x.DocStatus == DocStatuses.Confirmed)
                .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
                .OrderByDescending(x => x.ConfirmedAt ?? x.CreatedAt)
                .Select(x => new { x.Id, x.DocNo, x.CreatedAt, x.ConfirmedAt })
                .ToListAsync(ct);

            if (list.Count == 0)
            {
                return;
            }

            docCounts[docType] = list.Count;
            foreach (var row in list.Take(MaxTodoPreviewItems))
            {
                items.Add(new DashboardTodoItemDto
                {
                    Id = row.Id,
                    DocType = docType,
                    DocTypeName = docTypeName,
                    DocNo = row.DocNo,
                    Summary = $"{docTypeName} · 已确认待审核",
                    StatusLabel = "待审核",
                    CreatedAt = row.ConfirmedAt ?? row.CreatedAt,
                    TargetPath = $"/lc/{docType}/{row.Id}"
                });
            }
        }

        await CollectAsync<WmsPurOrderHeader>(PurchaseDocTypes.Order, "采购订单");
        await CollectAsync<WmsPurDeliveryHeader>(PurchaseDocTypes.Delivery, "采购送货单");
        await CollectAsync<WmsPurReceiveHeader>(PurchaseDocTypes.Receive, "采购收货单");
        await CollectAsync<WmsPurIqcHeader>(PurchaseDocTypes.Iqc, "来料检验单");
        await CollectAsync<WmsPurReceiptHeader>(PurchaseDocTypes.Receipt, "采购入库单");
        await CollectAsync<WmsPurTempReceiptHeader>(PurchaseDocTypes.TempReceipt, "采购暂收单");
        await CollectAsync<WmsPurReturnHeader>(PurchaseDocTypes.Return, "采购退货单");
        await CollectAsync<WmsSalOrderHeader>(SalesDocTypes.Order, "销售订单");
        await CollectAsync<WmsSalDeliveryHeader>(SalesDocTypes.Delivery, "销售出库单");
        await CollectAsync<WmsSalReturnHeader>(SalesDocTypes.Return, "销售退货单");
        await CollectAsync<WmsOthInApplyHeader>(OtherScrapDocTypes.OthInApply, "其他入库申请单");
        await CollectAsync<WmsOthInHeader>(OtherScrapDocTypes.OthIn, "其他入库单");
        await CollectAsync<WmsOthOutApplyHeader>(OtherScrapDocTypes.OthOutApply, "其他出库申请单");
        await CollectAsync<WmsOthOutHeader>(OtherScrapDocTypes.OthOut, "其他出库单");
        await CollectAsync<WmsScrapHeader>(OtherScrapDocTypes.Scrap, "库存报废单");
        await CollectAsync<WmsMoveHeader>(TransferDocTypes.Move, "同仓移库单");
        await CollectAsync<WmsTransferHeader>(TransferDocTypes.Transfer, "仓间调拨单");
        await CollectAsync<WmsStkPlanHeader>(StocktakeDocTypes.Plan, "盘点计划单");
        await CollectAsync<WmsStkDiffHeader>(StocktakeDocTypes.Diff, "盘点差异单");
        await CollectAsync<WmsStkAdjustHeader>(StocktakeDocTypes.Adjust, "盘点调整单");
        await CollectAsync<WmsOpeningHeader>(OpeningDocTypes.Opening, "期初库存单");

        if (auditableDocTypes.Count == 0)
        {
            return null;
        }

        var totalCount = docCounts.Values.Sum();
        var topDocType = docCounts.Count > 0
            ? docCounts.OrderByDescending(kv => kv.Value).First().Key
            : auditableDocTypes[0];

        return new DashboardTodoCardDto
        {
            Key = "pending_audit",
            Title = "待审核",
            Description = "已确认等待当前角色审批的单据",
            Count = totalCount,
            TargetPath = $"/lc/{topDocType}?docStatus=1",
            Severity = totalCount > 0 ? "warning" : "normal",
            Items = items.OrderByDescending(x => x.CreatedAt).Take(MaxTodoPreviewItems).ToList()
        };
    }

    private async Task<DashboardTodoCardDto> BuildPendingTransferInCardAsync(CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var list = hasWhScope && allowedWhIds.Count == 0
            ? []
            : await db.Queryable<WmsTransferHeader>()
                .Where(x => !x.IsDeleted
                    && x.DocStatus == DocStatuses.Audited
                    && (x.TransferStatus == TransferStatuses.InTransit || x.TransferStatus == TransferStatuses.PartialIn))
                .WhereIF(hasWhScope, x =>
                    (x.ToWarehouseId != null && allowedWhIds.Contains(x.ToWarehouseId.Value))
                    || (x.WarehouseId != null && allowedWhIds.Contains(x.WarehouseId.Value)))
                .OrderByDescending(x => x.AuditedAt ?? x.CreatedAt)
                .Select(x => new { x.Id, x.DocNo, x.TransferStatus, x.TransferDate, x.CreatedAt, x.AuditedAt })
                .ToListAsync(ct);

        var items = list.Take(MaxTodoPreviewItems).Select(x => new DashboardTodoItemDto
        {
            Id = x.Id,
            DocType = TransferDocTypes.Transfer,
            DocTypeName = "仓间调拨单",
            DocNo = x.DocNo,
            Summary = x.TransferDate.HasValue
                ? $"调拨日期 {x.TransferDate.Value:yyyy-MM-dd}"
                : "调出在途，待调入确认",
            StatusLabel = x.TransferStatus == TransferStatuses.PartialIn ? "部分调入" : "在途待确认",
            CreatedAt = x.AuditedAt ?? x.CreatedAt,
            TargetPath = $"/lc/{TransferDocTypes.Transfer}/{x.Id}"
        }).ToList();

        return new DashboardTodoCardDto
        {
            Key = "pending_transfer_in",
            Title = "待调入确认",
            Description = "已调出在途等待收货确认的仓间调拨单",
            Count = list.Count,
            TargetPath = $"/lc/{TransferDocTypes.Transfer}?docStatus=2",
            Severity = list.Count > 0 ? "warning" : "normal",
            Items = items
        };
    }

    private async Task<DashboardTodoCardDto> BuildPendingIqcCardAsync(CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var list = hasWhScope && allowedWhIds.Count == 0
            ? []
            : await db.Queryable<WmsPurIqcHeader>()
                .Where(x => !x.IsDeleted && x.DocStatus < DocStatuses.Audited)
                .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
                .OrderByDescending(x => x.CreatedAt)
                .Select(x => new { x.Id, x.DocNo, x.DocStatus, x.Conclusion, x.InspectDate, x.CreatedAt })
                .ToListAsync(ct);

        var items = list.Take(MaxTodoPreviewItems).Select(x => new DashboardTodoItemDto
        {
            Id = x.Id,
            DocType = PurchaseDocTypes.Iqc,
            DocTypeName = "来料检验单",
            DocNo = x.DocNo,
            Summary = string.IsNullOrWhiteSpace(x.Conclusion)
                ? "等待质检录入判定"
                : $"当前结论：{FormatIqcConclusionLabel(x.Conclusion)}",
            StatusLabel = x.DocStatus == DocStatuses.Confirmed ? "已确认待审" : "待检验",
            CreatedAt = x.InspectDate ?? x.CreatedAt,
            TargetPath = $"/lc/{PurchaseDocTypes.Iqc}/{x.Id}"
        }).ToList();

        return new DashboardTodoCardDto
        {
            Key = "pending_iqc",
            Title = "待检验",
            Description = "待执行或待审核的来料质量检验单",
            Count = list.Count,
            TargetPath = $"/lc/{PurchaseDocTypes.Iqc}?docStatus=0",
            Severity = list.Count > 0 ? "warning" : "normal",
            Items = items
        };
    }

    private async Task<DashboardTodoCardDto> BuildPendingMrbCardAsync(CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var list = hasWhScope && allowedWhIds.Count == 0
            ? []
            : await db.Queryable<QmNonconformingReview>()
                .Where(x => !x.IsDeleted && x.Status == NonconformingReviewStatuses.Pending)
                .WhereIF(hasWhScope, x => allowedWhIds.Contains(x.WarehouseId))
                .OrderByDescending(x => x.CreatedAt)
                .Select(x => new { x.Id, x.ReviewNo, x.IqcDocNo, x.Qty, x.DefectDesc, x.CreatedAt })
                .ToListAsync(ct);

        var items = list.Take(MaxTodoPreviewItems).Select(x => new DashboardTodoItemDto
        {
            Id = x.Id,
            DocType = "qm_nonconforming_review",
            DocTypeName = "不合格品评审",
            DocNo = x.ReviewNo,
            Summary = $"来源 {x.IqcDocNo} · 冻结数量 {x.Qty:0.##}",
            StatusLabel = "待评审",
            CreatedAt = x.CreatedAt,
            TargetPath = "/quality/nonconforming"
        }).ToList();

        return new DashboardTodoCardDto
        {
            Key = "pending_mrb",
            Title = "待不合格品评审",
            Description = "检验不合格自动冻结等待退货/让步/报废评审的记录",
            Count = list.Count,
            TargetPath = "/quality/nonconforming",
            Severity = list.Count > 0 ? "danger" : "normal",
            Items = items
        };
    }

    private static DashboardTodoCardDto BuildMyTasksCard(
        TaskCountDto taskCount,
        IReadOnlyList<TaskDto> myTasks)
    {
        var active = myTasks
            .Where(t => t.Status is TaskStatuses.Open or TaskStatuses.InProgress)
            .OrderBy(t => t.DueAt ?? DateTime.MaxValue)
            .Take(MaxTodoPreviewItems)
            .Select(t => new DashboardTodoItemDto
            {
                Id = t.Id,
                DocType = "sys_task",
                DocTypeName = FormatTaskTypeName(t.Type),
                DocNo = t.Title,
                Summary = t.DueAt.HasValue ? $"截止 {t.DueAt.Value.ToLocalTime():MM-dd HH:mm}" : "指派给我的协作任务",
                StatusLabel = t.Status == TaskStatuses.InProgress ? "处理中" : "待处理",
                CreatedAt = t.CreatedAt,
                TargetPath = "/system/tasks"
            })
            .ToList();

        return new DashboardTodoCardDto
        {
            Key = "my_tasks",
            Title = "待处理任务",
            Description = "指派给当前账号或所属角色/处理组的任务",
            Count = taskCount.Count,
            TargetPath = "/system/tasks",
            Severity = taskCount.Count > 0 ? "warning" : "normal",
            Items = active
        };
    }

    private async Task<(int Total, IReadOnlyList<DashboardLowStockItemDto> Items)> BuildLowStockAlertsAsync(
        CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (hasWhScope && allowedWhIds.Count == 0)
        {
            return (0, []);
        }

        var materials = await db.Queryable<MdMaterial>()
            .Where(m => !m.IsDeleted && m.Status == 1 && m.SafetyStock > 0)
            .Select(m => new { m.Id, m.Code, m.Name, m.Spec, m.SafetyStock })
            .ToListAsync(ct);

        if (materials.Count == 0)
        {
            return (0, []);
        }

        var balances = await db.Queryable<InvBalance>()
            .Where(b => !b.IsDeleted && !b.NeedsCheck)
            .WhereIF(hasWhScope, b => allowedWhIds.Contains(b.WarehouseId))
            .Select(b => new { b.MaterialId, b.OnHand, b.Locked })
            .ToListAsync(ct);

        var stockByMaterial = balances
            .GroupBy(b => b.MaterialId)
            .ToDictionary(
                g => g.Key,
                g => (
                    OnHand: g.Sum(x => x.OnHand),
                    Available: g.Sum(x => Math.Max(0m, x.OnHand - x.Locked))
                ));

        var alerts = new List<DashboardLowStockItemDto>();
        foreach (var mat in materials)
        {
            stockByMaterial.TryGetValue(mat.Id, out var stock);
            if (stock.Available < mat.SafetyStock)
            {
                alerts.Add(new DashboardLowStockItemDto
                {
                    MaterialId = mat.Id,
                    MaterialCode = mat.Code,
                    MaterialName = mat.Name,
                    Spec = mat.Spec,
                    SafetyStock = mat.SafetyStock,
                    OnHandQty = stock.OnHand,
                    AvailableQty = stock.Available,
                    ShortageQty = mat.SafetyStock - stock.Available,
                    TargetPath = $"/inventory/balances?materialId={mat.Id}"
                });
            }
        }

        var ordered = alerts
            .OrderByDescending(x => x.SafetyStock > 0 ? x.ShortageQty / x.SafetyStock : 0m)
            .ThenByDescending(x => x.ShortageQty)
            .ThenBy(x => x.MaterialCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (ordered.Count, ordered.Take(MaxAlertItems).ToList());
    }

    private async Task<(int Total, int ExpiredTotal, IReadOnlyList<DashboardExpiringItemDto> Items)>
        BuildExpiringAlertsAsync(DateTime today, int warnDays, CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (hasWhScope && allowedWhIds.Count == 0)
        {
            return (0, 0, []);
        }

        var cutoff = today.AddDays(warnDays);

        var barcodes = await db.Queryable<BcBarcode>()
            .Where(b => !b.IsDeleted
                && b.FlowStatus == BarcodeFlowStatuses.InStock
                && b.ValidStatus == BarcodeValidStatuses.Normal
                && b.ExpireDate != null
                && b.MaterialId != null
                && b.Qty > 0)
            .WhereIF(hasWhScope, b => b.WarehouseId != null && allowedWhIds.Contains(b.WarehouseId.Value))
            .Select(b => new
            {
                b.Code,
                b.MaterialId,
                b.WarehouseId,
                b.LocationId,
                b.LotNo,
                b.Qty,
                b.ExpireDate
            })
            .ToListAsync(ct);

        var nonBarcodeBalances = await db.Queryable<InvBalance>()
            .Where(b => !b.IsDeleted && !b.NeedsCheck && b.OnHand > 0 && (b.ExpireDate != null || b.FirstInDate != null))
            .WhereIF(hasWhScope, b => allowedWhIds.Contains(b.WarehouseId))
            .Select(b => new
            {
                b.MaterialId,
                b.WarehouseId,
                b.LocationId,
                b.LotNo,
                b.OnHand,
                b.FirstInDate,
                b.ExpireDate
            })
            .ToListAsync(ct);

        var shelfLifeMaterials = await db.Queryable<MdMaterial>()
            .Where(m => !m.IsDeleted
                && m.Status == 1
                && m.ShelfLifeDays != null
                && m.ShelfLifeDays > 0)
            .Select(m => new { m.Id, m.Code, m.Name, m.ControlType, m.ShelfLifeDays })
            .ToListAsync(ct);

        var materialIds = barcodes
            .Where(b => b.MaterialId.HasValue)
            .Select(b => b.MaterialId!.Value)
            .Concat(nonBarcodeBalances.Select(b => b.MaterialId))
            .Distinct()
            .ToList();

        if (materialIds.Count == 0)
        {
            return (0, 0, []);
        }

        var materialsMap = (await db.Queryable<MdMaterial>()
                .Where(m => !m.IsDeleted && materialIds.Contains(m.Id))
                .Select(m => new { m.Id, m.Code, m.Name })
                .ToListAsync(ct))
            .ToDictionary(m => m.Id, m => (m.Code, m.Name));

        var warehouseIds = barcodes
            .Where(b => b.WarehouseId.HasValue)
            .Select(b => b.WarehouseId!.Value)
            .Concat(nonBarcodeBalances.Select(b => b.WarehouseId))
            .Distinct()
            .ToList();

        var warehouseMap = warehouseIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdWarehouse>()
                    .Where(w => !w.IsDeleted && warehouseIds.Contains(w.Id))
                    .Select(w => new { w.Id, w.Name })
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id, w => w.Name);

        var locationIds = barcodes
            .Where(b => b.LocationId.HasValue)
            .Select(b => b.LocationId!.Value)
            .Concat(nonBarcodeBalances.Select(b => b.LocationId))
            .Distinct()
            .ToList();

        var locationMap = locationIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdLocation>()
                    .Where(l => !l.IsDeleted && locationIds.Contains(l.Id))
                    .Select(l => new { l.Id, l.Name })
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id, l => l.Name);

        var alerts = new List<DashboardExpiringItemDto>();

        foreach (var b in barcodes)
        {
            if (b.MaterialId is not > 0 || b.ExpireDate is null)
            {
                continue;
            }

            var expireDate = NormalizeLocalDate(b.ExpireDate.Value);
            if (expireDate > cutoff)
            {
                continue;
            }

            var matId = b.MaterialId.Value;
            var whId = b.WarehouseId ?? 0;
            materialsMap.TryGetValue(matId, out var mat);
            warehouseMap.TryGetValue(whId, out var whName);
            string? locName = null;
            if (b.LocationId.HasValue)
            {
                locationMap.TryGetValue(b.LocationId.Value, out locName);
            }

            var daysRemaining = (int)(expireDate - today).TotalDays;
            alerts.Add(new DashboardExpiringItemDto
            {
                SourceKind = "barcode",
                BarcodeCode = b.Code,
                MaterialId = matId,
                MaterialCode = mat.Code ?? string.Empty,
                MaterialName = mat.Name ?? "-",
                WarehouseId = whId,
                WarehouseName = whName ?? "-",
                LocationName = locName,
                LotNo = b.LotNo ?? string.Empty,
                Qty = b.Qty,
                ExpireDate = expireDate,
                DaysRemaining = daysRemaining,
                IsExpired = daysRemaining < 0,
                TargetPath = BuildBalanceDrilldownPath(matId, whId)
            });
        }

        var barcodeWithExpireQtyByDim = barcodes
            .Where(b => b.MaterialId.HasValue && b.WarehouseId.HasValue && b.LocationId.HasValue && b.ExpireDate.HasValue)
            .GroupBy(b => (
                MaterialId: b.MaterialId!.Value,
                WarehouseId: b.WarehouseId!.Value,
                LocationId: b.LocationId!.Value,
                LotNo: InventoryLotHelper.NormalizeLotNo(b.LotNo)))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));

        var shelfLifeNoneMap = shelfLifeMaterials
            .Where(m => string.Equals(m.ControlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
                && m.ShelfLifeDays is > 0)
            .ToDictionary(m => m.Id, m => m.ShelfLifeDays ?? 0);

        foreach (var bal in nonBarcodeBalances)
        {
            var dimKey = (bal.MaterialId, bal.WarehouseId, bal.LocationId, InventoryLotHelper.NormalizeLotNo(bal.LotNo));
            var coveredQty = barcodeWithExpireQtyByDim.GetValueOrDefault(dimKey, 0m);
            var uncoveredQty = bal.OnHand - coveredQty;
            if (uncoveredQty <= 0m)
            {
                continue;
            }

            DateTime? rawExpireDate = null;
            if (bal.ExpireDate.HasValue)
            {
                rawExpireDate = NormalizeLocalDate(bal.ExpireDate.Value);
            }
            else if (bal.FirstInDate.HasValue && shelfLifeNoneMap.TryGetValue(bal.MaterialId, out var shelfDays) && shelfDays > 0)
            {
                rawExpireDate = NormalizeLocalDate(bal.FirstInDate.Value).AddDays(shelfDays);
            }

            if (rawExpireDate is null)
            {
                continue;
            }

            var expireDate = rawExpireDate.Value;
            if (expireDate > cutoff)
            {
                continue;
            }

            materialsMap.TryGetValue(bal.MaterialId, out var mat);
            warehouseMap.TryGetValue(bal.WarehouseId, out var whName);
            locationMap.TryGetValue(bal.LocationId, out var locName);

            var daysRemaining = (int)(expireDate - today).TotalDays;
            alerts.Add(new DashboardExpiringItemDto
            {
                SourceKind = "balance",
                BarcodeCode = null,
                MaterialId = bal.MaterialId,
                MaterialCode = mat.Code ?? string.Empty,
                MaterialName = mat.Name ?? "-",
                WarehouseId = bal.WarehouseId,
                WarehouseName = whName ?? "-",
                LocationName = locName,
                LotNo = bal.LotNo ?? string.Empty,
                Qty = uncoveredQty,
                ExpireDate = expireDate,
                DaysRemaining = daysRemaining,
                IsExpired = daysRemaining < 0,
                TargetPath = BuildBalanceDrilldownPath(bal.MaterialId, bal.WarehouseId)
            });
        }

        var ordered = alerts
            .OrderBy(a => a.DaysRemaining)
            .ThenBy(a => a.MaterialCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var expiredTotal = ordered.Count(a => a.IsExpired);
        return (ordered.Count, expiredTotal, ordered.Take(MaxAlertItems).ToList());
    }

    private async Task<(int Total, IReadOnlyList<DashboardOverdueDocItemDto> Items)> BuildOverdueDocAlertsAsync(
        AnyPermissionPredicate hasAnyPerm,
        IReadOnlyList<TaskDto> myTasks,
        DateTime today,
        DateTime utcNow,
        CancellationToken ct)
    {
        var items = new List<DashboardOverdueDocItemDto>();

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (hasWhScope && allowedWhIds.Count == 0)
        {
            return (0, []);
        }

        if (hasAnyPerm("lc:pur_order:select", "lc:pur_receive:create"))
        {
            var rows = await db.Queryable<WmsPurOrderHeader>()
                .Where(x => !x.IsDeleted
                    && x.DocStatus <= DocStatuses.Audited
                    && x.Progress != DocProgresses.Completed
                    && x.DeliveryDate != null)
                .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
                .Select(x => new { x.Id, x.DocNo, x.DeliveryDate, x.DocStatus })
                .ToListAsync(ct);

            foreach (var r in rows)
            {
                var due = NormalizeLocalDate(r.DeliveryDate!.Value);
                if (due >= today)
                {
                    continue;
                }

                items.Add(new DashboardOverdueDocItemDto
                {
                    DocType = PurchaseDocTypes.Order,
                    DocTypeName = "采购订单",
                    DocId = r.Id,
                    DocNo = r.DocNo,
                    DueDate = due,
                    OverdueDays = (int)(today - due).TotalDays,
                    StatusLabel = FormatDocStatusLabel(r.DocStatus),
                    Summary = $"原定交货日期 {due:yyyy-MM-dd}",
                    TargetPath = $"/lc/{PurchaseDocTypes.Order}/{r.Id}"
                });
            }
        }

        if (hasAnyPerm("lc:pur_delivery:select", "lc:pur_receive:create"))
        {
            var rows = await db.Queryable<WmsPurDeliveryHeader>()
                .Where(x => !x.IsDeleted
                    && x.DocStatus <= DocStatuses.Audited
                    && x.Progress != DocProgresses.Completed
                    && x.DeliveryDate != null)
                .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
                .Select(x => new { x.Id, x.DocNo, x.DeliveryDate, x.DocStatus })
                .ToListAsync(ct);

            foreach (var r in rows)
            {
                var due = NormalizeLocalDate(r.DeliveryDate!.Value);
                if (due >= today)
                {
                    continue;
                }

                items.Add(new DashboardOverdueDocItemDto
                {
                    DocType = PurchaseDocTypes.Delivery,
                    DocTypeName = "采购送货单",
                    DocId = r.Id,
                    DocNo = r.DocNo,
                    DueDate = due,
                    OverdueDays = (int)(today - due).TotalDays,
                    StatusLabel = FormatDocStatusLabel(r.DocStatus),
                    Summary = $"原定交货日期 {due:yyyy-MM-dd}",
                    TargetPath = $"/lc/{PurchaseDocTypes.Delivery}/{r.Id}"
                });
            }
        }

        if (hasAnyPerm("lc:sal_order:select", "lc:sal_delivery:create"))
        {
            var rows = await db.Queryable<WmsSalOrderHeader>()
                .Where(x => !x.IsDeleted
                    && x.DocStatus <= DocStatuses.Audited
                    && x.Progress != DocProgresses.Completed
                    && x.DeliveryDate != null)
                .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
                .Select(x => new { x.Id, x.DocNo, x.DeliveryDate, x.DocStatus })
                .ToListAsync(ct);

            foreach (var r in rows)
            {
                var due = NormalizeLocalDate(r.DeliveryDate!.Value);
                if (due >= today)
                {
                    continue;
                }

                items.Add(new DashboardOverdueDocItemDto
                {
                    DocType = SalesDocTypes.Order,
                    DocTypeName = "销售订单",
                    DocId = r.Id,
                    DocNo = r.DocNo,
                    DueDate = due,
                    OverdueDays = (int)(today - due).TotalDays,
                    StatusLabel = FormatDocStatusLabel(r.DocStatus),
                    Summary = $"原定交货日期 {due:yyyy-MM-dd}",
                    TargetPath = $"/lc/{SalesDocTypes.Order}/{r.Id}"
                });
            }
        }

        if (hasAnyPerm("lc:stk_plan:select", "pda:stocktake:count"))
        {
            var rows = await db.Queryable<WmsStkPlanHeader>()
                .Where(x => !x.IsDeleted
                    && x.DocStatus <= DocStatuses.Audited
                    && x.Progress != DocProgresses.Completed
                    && x.PlanDate != null)
                .WhereIF(hasWhScope, x => x.WarehouseId == null || allowedWhIds.Contains(x.WarehouseId.Value))
                .Select(x => new { x.Id, x.DocNo, x.PlanDate, x.DocStatus })
                .ToListAsync(ct);

            foreach (var r in rows)
            {
                var due = NormalizeLocalDate(r.PlanDate!.Value);
                if (due >= today)
                {
                    continue;
                }

                items.Add(new DashboardOverdueDocItemDto
                {
                    DocType = StocktakeDocTypes.Plan,
                    DocTypeName = "盘点计划单",
                    DocId = r.Id,
                    DocNo = r.DocNo,
                    DueDate = due,
                    OverdueDays = (int)(today - due).TotalDays,
                    StatusLabel = FormatDocStatusLabel(r.DocStatus),
                    Summary = $"计划盘点日期 {due:yyyy-MM-dd}",
                    TargetPath = $"/lc/{StocktakeDocTypes.Plan}/{r.Id}"
                });
            }
        }

        if (hasAnyPerm("lc:inv_transfer:select", "lc:inv_transfer:action:confirm_in", "inv:balance:select"))
        {
            var rows = await db.Queryable<InvInTransit>()
                .Where(x => !x.IsDeleted
                    && (x.Status == InventoryInTransitStatuses.Open || x.Status == InventoryInTransitStatuses.Partial))
                .WhereIF(hasWhScope, x => allowedWhIds.Contains(x.FromWarehouseId) || allowedWhIds.Contains(x.ToWarehouseId))
                .Select(x => new { x.SourceId, x.SourceNo, x.DispatchedAt, x.Qty, x.ConfirmedQty })
                .ToListAsync(ct);

            foreach (var g in rows.GroupBy(x => x.SourceId))
            {
                var dispatched = NormalizeLocalDate(g.Min(x => x.DispatchedAt));
                var thresholdDate = dispatched.AddDays(InTransitOverdueDays);
                if (thresholdDate > today)
                {
                    continue;
                }

                var remainQty = g.Sum(x => Math.Max(0m, x.Qty - x.ConfirmedQty));
                var docNo = g.Select(x => x.SourceNo).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))
                    ?? g.Key.ToString(CultureInfo.InvariantCulture);
                items.Add(new DashboardOverdueDocItemDto
                {
                    DocType = TransferDocTypes.Transfer,
                    DocTypeName = "调拨在途",
                    DocId = g.Key,
                    DocNo = docNo,
                    DueDate = thresholdDate,
                    OverdueDays = Math.Max(1, (int)(today - dispatched).TotalDays),
                    StatusLabel = "在途超时",
                    Summary = $"调出超过 {InTransitOverdueDays} 天，剩余 {remainQty:0.##} 待调入",
                    TargetPath = $"/lc/{TransferDocTypes.Transfer}/{g.Key}"
                });
            }
        }

        foreach (var task in myTasks)
        {
            if (task.Status is not (TaskStatuses.Open or TaskStatuses.InProgress) || task.DueAt is null)
            {
                continue;
            }

            if (task.DueAt.Value >= utcNow)
            {
                continue;
            }

            var dueLocal = NormalizeLocalDate(task.DueAt.Value);
            items.Add(new DashboardOverdueDocItemDto
            {
                DocType = "sys_task",
                DocTypeName = "协作任务",
                DocId = task.Id,
                DocNo = task.Title,
                DueDate = dueLocal,
                OverdueDays = Math.Max(1, (int)(today - dueLocal).TotalDays),
                StatusLabel = "任务逾期",
                Summary = $"截止 {task.DueAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}",
                TargetPath = "/system/tasks"
            });
        }

        var ordered = items
            .OrderByDescending(x => x.OverdueDays)
            .ThenBy(x => x.DueDate)
            .ToList();

        return (ordered.Count, ordered.Take(MaxAlertItems).ToList());
    }

    private async Task<DashboardInventoryReportDto> BuildReportsAsync(
        int days,
        DateTime today,
        CancellationToken ct)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var startDate = today.AddDays(-(days - 1));
        var queryStart = startDate.AddDays(-2);

        var reversedOriginIds = (await db.Queryable<InvLedger>()
                .Where(l => !l.IsDeleted && l.ReversalOfId != null)
                .Select(l => l.ReversalOfId!.Value)
                .ToListAsync(ct))
            .ToHashSet();

        var ledgers = hasWhScope && allowedWhIds.Count == 0
            ? []
            : await db.Queryable<InvLedger>()
                .Where(l => !l.IsDeleted && l.ReversalOfId == null && l.OccurredAt >= queryStart)
                .WhereIF(hasWhScope, l => allowedWhIds.Contains(l.WarehouseId))
                .Select(l => new
                {
                    l.Id,
                    l.WarehouseId,
                    l.ChangeType,
                    l.Direction,
                    l.Qty,
                    l.OccurredAt
                })
                .ToListAsync(ct);

        var effective = ledgers
            .Where(l => !reversedOriginIds.Contains(l.Id))
            .Select(l => new
            {
                l.WarehouseId,
                l.ChangeType,
                Direction = l.Direction.Trim().ToLowerInvariant(),
                Qty = Math.Abs(l.Qty),
                LocalDate = NormalizeLocalDate(l.OccurredAt)
            })
            .Where(l => l.LocalDate >= startDate && l.LocalDate <= today)
            .ToList();

        var totalInQty = effective.Where(x => x.Direction == InventoryDirections.In).Sum(x => x.Qty);
        var totalOutQty = effective.Where(x => x.Direction == InventoryDirections.Out).Sum(x => x.Qty);
        var inCount = effective.Count(x => x.Direction == InventoryDirections.In);
        var outCount = effective.Count(x => x.Direction == InventoryDirections.Out);

        var otherInQty = effective
            .Where(x => x.Direction == InventoryDirections.In
                && string.Equals(x.ChangeType, InventoryChangeTypes.OtherInbound, StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Qty);

        var otherOutQty = effective
            .Where(x => x.Direction == InventoryDirections.Out
                && string.Equals(x.ChangeType, InventoryChangeTypes.OtherOutbound, StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Qty);

        var dailyMap = effective
            .GroupBy(x => x.LocalDate)
            .ToDictionary(g => g.Key, g => g.ToList());

        var dailySeries = new List<DashboardDailyInOutDto>(days);
        for (var d = startDate; d <= today; d = d.AddDays(1))
        {
            dailyMap.TryGetValue(d, out var dayRows);
            var dayIn = dayRows?.Where(x => x.Direction == InventoryDirections.In).Sum(x => x.Qty) ?? 0m;
            var dayOut = dayRows?.Where(x => x.Direction == InventoryDirections.Out).Sum(x => x.Qty) ?? 0m;
            var dayOtherIn = dayRows?
                .Where(x => x.Direction == InventoryDirections.In
                    && string.Equals(x.ChangeType, InventoryChangeTypes.OtherInbound, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Qty) ?? 0m;
            var dayOtherOut = dayRows?
                .Where(x => x.Direction == InventoryDirections.Out
                    && string.Equals(x.ChangeType, InventoryChangeTypes.OtherOutbound, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Qty) ?? 0m;

            dailySeries.Add(new DashboardDailyInOutDto
            {
                Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                InQty = dayIn,
                OutQty = dayOut,
                OtherInQty = dayOtherIn,
                OtherOutQty = dayOtherOut
            });
        }

        var changeTypeBreakdown = effective
            .GroupBy(x => (ChangeType: InventoryChangeTypes.Normalize(x.ChangeType), x.Direction))
            .Select(g =>
            {
                var qty = g.Sum(x => x.Qty);
                var denom = g.Key.Direction == InventoryDirections.In ? totalInQty : totalOutQty;
                return new DashboardChangeTypeStatDto
                {
                    ChangeType = g.Key.ChangeType,
                    ChangeTypeName = ChangeTypeNames.TryGetValue(g.Key.ChangeType, out var label)
                        ? label
                        : g.Key.Direction == InventoryDirections.In ? "其他变动入库" : "其他变动出库",
                    Direction = g.Key.Direction,
                    Qty = qty,
                    RatioPercent = denom > 0m ? Math.Round(qty / denom * 100m, 2) : 0m,
                    Count = g.Count()
                };
            })
            .OrderByDescending(x => x.Qty)
            .ToList();

        var warehouseIds = effective.Select(x => x.WarehouseId).Distinct().ToList();
        var warehouseMap = warehouseIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdWarehouse>()
                    .Where(w => !w.IsDeleted && warehouseIds.Contains(w.Id))
                    .Select(w => new { w.Id, w.Name })
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id, w => w.Name);

        var warehouseBreakdown = effective
            .GroupBy(x => x.WarehouseId)
            .Select(g => new DashboardWarehouseStatDto
            {
                WarehouseId = g.Key,
                WarehouseName = warehouseMap.TryGetValue(g.Key, out var name) ? name : $"仓库 #{g.Key}",
                InQty = g.Where(x => x.Direction == InventoryDirections.In).Sum(x => x.Qty),
                OutQty = g.Where(x => x.Direction == InventoryDirections.Out).Sum(x => x.Qty)
            })
            .OrderByDescending(x => x.InQty + x.OutQty)
            .Take(8)
            .ToList();

        return new DashboardInventoryReportDto
        {
            Days = days,
            StartDate = startDate,
            EndDate = today,
            TotalInQty = totalInQty,
            TotalOutQty = totalOutQty,
            NetQty = totalInQty - totalOutQty,
            InCount = inCount,
            OutCount = outCount,
            OtherInQty = otherInQty,
            OtherInRatioPercent = totalInQty > 0m ? Math.Round(otherInQty / totalInQty * 100m, 2) : 0m,
            OtherOutQty = otherOutQty,
            OtherOutRatioPercent = totalOutQty > 0m ? Math.Round(otherOutQty / totalOutQty * 100m, 2) : 0m,
            DailySeries = dailySeries,
            ChangeTypeBreakdown = changeTypeBreakdown,
            WarehouseBreakdown = warehouseBreakdown
        };
    }

    private bool TryGetRestrictedWarehouses(out IReadOnlyList<long> allowedWhIds)
    {
        if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses)
        {
            allowedWhIds = dataScopeContext.Current.AllowedWarehouseIds;
            return true;
        }

        allowedWhIds = [];
        return false;
    }

    private static DateTime NormalizeLocalDate(DateTime value)
        => value.Kind == DateTimeKind.Utc ? value.ToLocalTime().Date : value.Date;

    private static string BuildBalanceDrilldownPath(long materialId, long warehouseId)
        => warehouseId > 0
            ? $"/inventory/balances?materialId={materialId}&warehouseId={warehouseId}"
            : $"/inventory/balances?materialId={materialId}";

    private static string FormatDocStatusLabel(int docStatus) => docStatus switch
    {
        DocStatuses.Draft => "草稿待确认",
        DocStatuses.Confirmed => "已确认待审",
        DocStatuses.Audited => "已审核执行中",
        DocStatuses.Closed => "已关闭",
        _ => "处理中"
    };

    private static string FormatIqcConclusionLabel(string? conclusion)
    {
        if (string.IsNullOrWhiteSpace(conclusion))
        {
            return "待判定";
        }

        return conclusion.Trim().ToLowerInvariant() switch
        {
            PurchaseIqcConclusions.Pending => "待判定",
            PurchaseIqcConclusions.Qualified => "合格",
            PurchaseIqcConclusions.PartialQualified => "部分合格",
            PurchaseIqcConclusions.Unqualified => "不合格",
            _ => "待判定"
        };
    }

    private static string FormatTaskTypeName(string? taskType)
    {
        if (string.IsNullOrWhiteSpace(taskType))
        {
            return "协作任务";
        }

        return taskType.Trim().ToLowerInvariant() switch
        {
            "qc_follow" => "质检跟进",
            "mrb_review" => "不合格品评审",
            "transfer_in" => "调拨调入确认",
            "transfer_short_handle" => "调拨少收差异处理",
            "lc_transition_draft" => "推单草稿补全",
            "stocktake" or "stk_plan" => "盘点任务",
            "iqc" or "pur_iqc" => "来料检验",
            "receive" or "pur_receive" => "采购收货",
            "manual" or "collab" or "general" => "协作任务",
            _ => "协作任务"
        };
    }
}
