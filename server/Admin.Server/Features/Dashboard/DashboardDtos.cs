namespace Admin.Server.Features.Dashboard;

public sealed class DashboardOverviewDto
{
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
    public IReadOnlyList<string> RoleNames { get; set; } = [];
    public string RoleSummary { get; set; } = string.Empty;
    public int ExpiryWarnDays { get; set; } = 30;
    public IReadOnlyList<DashboardTodoCardDto> Todos { get; set; } = [];
    public bool CanViewInventoryAlerts { get; set; }
    public bool CanViewReports { get; set; }
    public int LowStockTotal { get; set; }
    public IReadOnlyList<DashboardLowStockItemDto> LowStockAlerts { get; set; } = [];
    public int ExpiringTotal { get; set; }
    public int ExpiredTotal { get; set; }
    public IReadOnlyList<DashboardExpiringItemDto> ExpiringAlerts { get; set; } = [];
    public int OverdueDocTotal { get; set; }
    public IReadOnlyList<DashboardOverdueDocItemDto> OverdueDocAlerts { get; set; } = [];
    public DashboardInventoryReportDto? Reports { get; set; }
}

public sealed class DashboardTodoCardDto
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int Count { get; set; }
    public string TargetPath { get; set; } = string.Empty;
    public string Severity { get; set; } = "normal";
    public IReadOnlyList<DashboardTodoItemDto> Items { get; set; } = [];
}

public sealed class DashboardTodoItemDto
{
    public long Id { get; set; }
    public string DocType { get; set; } = string.Empty;
    public string DocTypeName { get; set; } = string.Empty;
    public string DocNo { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string TargetPath { get; set; } = string.Empty;
}

public sealed class DashboardLowStockItemDto
{
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public string? Spec { get; set; }
    public decimal SafetyStock { get; set; }
    public decimal OnHandQty { get; set; }
    public decimal AvailableQty { get; set; }
    public decimal ShortageQty { get; set; }
    public string TargetPath { get; set; } = string.Empty;
}

public sealed class DashboardExpiringItemDto
{
    public string SourceKind { get; set; } = "barcode";
    public string? BarcodeCode { get; set; }
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public string? LocationName { get; set; }
    public string LotNo { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public DateTime ExpireDate { get; set; }
    public int DaysRemaining { get; set; }
    public bool IsExpired { get; set; }
    public string TargetPath { get; set; } = string.Empty;
}

public sealed class DashboardOverdueDocItemDto
{
    public string DocType { get; set; } = string.Empty;
    public string DocTypeName { get; set; } = string.Empty;
    public long DocId { get; set; }
    public string DocNo { get; set; } = string.Empty;
    public DateTime DueDate { get; set; }
    public int OverdueDays { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
}

public sealed class DashboardInventoryReportDto
{
    public int Days { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal TotalInQty { get; set; }
    public decimal TotalOutQty { get; set; }
    public decimal NetQty { get; set; }
    public int InCount { get; set; }
    public int OutCount { get; set; }
    public decimal OtherInQty { get; set; }
    public decimal OtherInRatioPercent { get; set; }
    public decimal OtherOutQty { get; set; }
    public decimal OtherOutRatioPercent { get; set; }
    public IReadOnlyList<DashboardDailyInOutDto> DailySeries { get; set; } = [];
    public IReadOnlyList<DashboardChangeTypeStatDto> ChangeTypeBreakdown { get; set; } = [];
    public IReadOnlyList<DashboardWarehouseStatDto> WarehouseBreakdown { get; set; } = [];
}

public sealed class DashboardDailyInOutDto
{
    public string Date { get; set; } = string.Empty;
    public decimal InQty { get; set; }
    public decimal OutQty { get; set; }
    public decimal OtherInQty { get; set; }
    public decimal OtherOutQty { get; set; }
}

public sealed class DashboardChangeTypeStatDto
{
    public string ChangeType { get; set; } = string.Empty;
    public string ChangeTypeName { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public decimal RatioPercent { get; set; }
    public int Count { get; set; }
}

public sealed class DashboardWarehouseStatDto
{
    public long WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public decimal InQty { get; set; }
    public decimal OutQty { get; set; }
}
