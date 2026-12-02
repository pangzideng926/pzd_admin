using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Config;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.Warehouse.Opening.Entities;
using SqlSugar;

namespace Admin.Server.Features.Onboarding;

public interface IOnboardingService
{
    Task<OnboardingStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<OnboardingStatusDto> CompleteAsync(CancellationToken ct = default);
    Task<OnboardingStatusDto> DismissAsync(CancellationToken ct = default);
    Task<OnboardingStatusDto> ReopenAsync(CancellationToken ct = default);
}

public sealed class OnboardingService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    ISysConfigService sysConfigService) : IOnboardingService
{
    private const string ConfigKey = "onboarding.state";

    private sealed class PersistedOnboardingState
    {
        public bool Dismissed { get; set; }
        public bool ForceCompleted { get; set; }
        public DateTime? CompletedAt { get; set; }
    }

    public async Task<OnboardingStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var state = await LoadStateAsync(tenantId, ct);
        return await BuildStatusDtoAsync(state, ct);
    }

    public async Task<OnboardingStatusDto> CompleteAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var state = await LoadStateAsync(tenantId, ct);
        state.ForceCompleted = true;
        state.CompletedAt ??= DateTime.UtcNow;
        await SaveStateAsync(tenantId, state, ct);
        return await BuildStatusDtoAsync(state, ct);
    }

    public async Task<OnboardingStatusDto> DismissAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var state = await LoadStateAsync(tenantId, ct);
        state.Dismissed = true;
        await SaveStateAsync(tenantId, state, ct);
        return await BuildStatusDtoAsync(state, ct);
    }

    public async Task<OnboardingStatusDto> ReopenAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var state = await LoadStateAsync(tenantId, ct);
        state.Dismissed = false;
        await SaveStateAsync(tenantId, state, ct);
        return await BuildStatusDtoAsync(state, ct);
    }

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? throw new UnauthorizedAccessException("无法识别当前租户上下文");

    private async Task<PersistedOnboardingState> LoadStateAsync(long tenantId, CancellationToken ct)
    {
        var raw = await sysConfigService.GetValueAsync(tenantId, ConfigKey, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new PersistedOnboardingState();
        }

        try
        {
            return JsonSerializer.Deserialize<PersistedOnboardingState>(raw, AdminJsonOptions.Default)
                ?? new PersistedOnboardingState();
        }
        catch (JsonException)
        {
            return new PersistedOnboardingState();
        }
    }

    private Task SaveStateAsync(long tenantId, PersistedOnboardingState state, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(state, AdminJsonOptions.Default);
        return sysConfigService.SetValueAsync(tenantId, ConfigKey, json, "新客户初始化向导状态", ct);
    }

    private async Task<OnboardingStatusDto> BuildStatusDtoAsync(PersistedOnboardingState state, CancellationToken ct)
    {
        var orgCount = await db.Queryable<SysOrg>().Where(x => !x.IsDeleted && x.Status == 1).CountAsync(ct);
        var uomCount = await db.Queryable<MdUom>().Where(x => !x.IsDeleted && x.Status == 1).CountAsync(ct);
        var whCount = await db.Queryable<MdWarehouse>().Where(x => !x.IsDeleted && x.Status == 1).CountAsync(ct);
        var locCount = await db.Queryable<MdLocation>().Where(x => !x.IsDeleted && x.Status == 1).CountAsync(ct);
        var matCount = await db.Queryable<MdMaterial>().Where(x => !x.IsDeleted && x.Status == 1).CountAsync(ct);
        var partnerTotal = await db.Queryable<MdPartner>().Where(x => !x.IsDeleted && x.Status == 1).CountAsync(ct);
        var supplierCount = await db.Queryable<MdPartner>().Where(x => !x.IsDeleted && x.Status == 1 && x.IsSupplier).CountAsync(ct);
        var customerCount = await db.Queryable<MdPartner>().Where(x => !x.IsDeleted && x.Status == 1 && x.IsCustomer).CountAsync(ct);

        var openingTotal = await db.Queryable<WmsOpeningHeader>().Where(x => !x.IsDeleted).CountAsync(ct);
        var openingAudited = await db.Queryable<WmsOpeningHeader>()
            .Where(x => !x.IsDeleted && x.DocStatus == DocStatuses.Audited)
            .CountAsync(ct);
        var positiveBalances = await db.Queryable<InvBalance>()
            .Where(x => !x.IsDeleted && x.OnHand > 0)
            .CountAsync(ct);

        var steps = new List<OnboardingStepDto>
        {
            new()
            {
                Key = "org",
                Order = 1,
                Title = "组织架构设置",
                Description = "确认公司主体与部门层级，为人员与单据归属提供组织口径。",
                Completed = orgCount > 0,
                Count = orgCount,
                Summary = orgCount > 0 ? $"已配置 {orgCount} 个启用组织/部门" : "暂未创建启用组织",
                Metrics = [new() { Label = "启用组织数", Value = orgCount }],
                ManagePath = "/system/orgs",
                ManageLabel = "管理组织架构",
                ImportPages = []
            },
            new()
            {
                Key = "warehouse",
                Order = 2,
                Title = "仓库与库位档案",
                Description = "先维护计量单位（如 个/箱/kg），再建立仓库与货架库位体系。",
                Completed = whCount > 0 && locCount > 0,
                Count = whCount + locCount,
                Summary = $"单位 {uomCount} 项 · 仓库 {whCount} 个 · 库位 {locCount} 个",
                Metrics =
                [
                    new() { Label = "计量单位", Value = uomCount },
                    new() { Label = "仓库数", Value = whCount },
                    new() { Label = "库位数", Value = locCount }
                ],
                ManagePath = "/lc/md_warehouse",
                ManageLabel = "前往仓库档案",
                ImportPages =
                [
                    new() { PageCode = "md_uom", PageName = "计量单位", PermissionCode = "lc:md_uom:import" },
                    new() { PageCode = "md_warehouse", PageName = "仓库档案", PermissionCode = "lc:md_warehouse:import" },
                    new() { PageCode = "md_location", PageName = "库位档案", PermissionCode = "lc:md_location:import" }
                ]
            },
            new()
            {
                Key = "material",
                Order = 3,
                Title = "物料主数据",
                Description = "配置物料编码、名称、管控方式（单品/批次/品号）及安全库存，导入时自动跳过错行并支持编码反查单位。",
                Completed = matCount > 0,
                Count = matCount,
                Summary = matCount > 0 ? $"已建立 {matCount} 种启用物料" : "请先录入或导入物料主数据",
                Metrics = [new() { Label = "启用物料", Value = matCount }],
                ManagePath = "/lc/md_material",
                ManageLabel = "前往物料列表",
                ImportPages =
                [
                    new() { PageCode = "md_material_category", PageName = "物料分类", PermissionCode = "lc:md_material_category:import" },
                    new() { PageCode = "md_material", PageName = "物料档案", PermissionCode = "lc:md_material:import" }
                ]
            },
            new()
            {
                Key = "partner",
                Order = 4,
                Title = "供应商与客户",
                Description = "导入或维护采购供应商及销售客户往来单位信息，支撑采购收货与销售出库业务。",
                Completed = partnerTotal > 0,
                Count = partnerTotal,
                Summary = $"供应商 {supplierCount} 家 · 客户 {customerCount} 家",
                Metrics =
                [
                    new() { Label = "供应商", Value = supplierCount },
                    new() { Label = "客户", Value = customerCount }
                ],
                ManagePath = "/lc/md_partner",
                ManageLabel = "前往往来单位",
                ImportPages =
                [
                    new() { PageCode = "md_partner", PageName = "往来单位（供应商/客户）", PermissionCode = "lc:md_partner:import" }
                ]
            },
            new()
            {
                Key = "opening_stock",
                Order = 5,
                Title = "期初库存导入",
                Description = "使用专用「期初库存单（inv_opening）」建账过账，记为期初入库（opening_inbound），不再借用其他入库。",
                Completed = openingAudited > 0 || positiveBalances > 0,
                Count = openingTotal,
                Summary = openingAudited > 0
                    ? $"已审核期初单 {openingAudited} 笔，现有库存记录 {positiveBalances} 条"
                    : $"已创建期初单 {openingTotal} 笔（待审核），库存记录 {positiveBalances} 条",
                Metrics =
                [
                    new() { Label = "期初单总数", Value = openingTotal },
                    new() { Label = "已审核入账", Value = openingAudited },
                    new() { Label = "有效库存行", Value = positiveBalances }
                ],
                ManagePath = "/lc/inv_opening",
                ManageLabel = "前往期初库存单",
                ImportPages =
                [
                    new() { PageCode = "inv_opening", PageName = "期初库存单", PermissionCode = "lc:inv_opening:import" }
                ]
            }
        };

        var completedCount = steps.Count(s => s.Completed);
        var isCompleted = state.ForceCompleted || completedCount == steps.Count;

        return new OnboardingStatusDto
        {
            IsCompleted = isCompleted,
            Dismissed = state.Dismissed,
            CompletedAt = isCompleted ? (state.CompletedAt ?? DateTime.UtcNow) : null,
            CompletedStepCount = completedCount,
            TotalStepCount = steps.Count,
            Steps = steps
        };
    }
}
