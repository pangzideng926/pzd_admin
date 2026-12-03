using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Publish;

/// <summary>
/// 低代码页面发布服务接口。
/// </summary>
public interface IPagePublishService
{
    Task<PublishPreviewDto> PreviewAsync(long pageId, CancellationToken ct = default);
    Task<PublishOutcome> PublishAsync(long pageId, PublishPageRequest request, CancellationToken ct = default);
}

/// <summary>
/// 低代码页面发布服务：事务内执行 DDL、保存版本快照、同步元数据表与菜单按钮权限。
/// </summary>
public sealed class PagePublishService(
    ISqlSugarClient db,
    ILowCodeDdlExecutor ddlExecutor,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMemoryCache cache,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : IPagePublishService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly (string Action, string Title)[] StandardButtonOrder =
    [
        (PermissionActions.Create, "新增"),
        (PermissionActions.Update, "编辑"),
        (PermissionActions.Delete, "删除"),
        (PermissionActions.Import, "导入"),
        (PermissionActions.Export, "导出"),
        (PermissionActions.Audit, "审核/确认"),
        (PermissionActions.Unaudit, "反审核/取消确认"),
        (PermissionActions.Other, "更多功能")
    ];

    public async Task<PublishPreviewDto> PreviewAsync(long pageId, CancellationToken ct = default)
    {
        var page = await LoadPageAsync(pageId, ct);
        var (draftConfig, diff) = await PreparePublishPlanAsync(page, ct);
        var publishedConfig = await LoadPublishedConfigAsync(page, ct);
        var configChanges = PageConfigDiffCalculator.Calculate(publishedConfig, draftConfig);

        return new PublishPreviewDto
        {
            HasDestructiveChanges = diff.HasDestructiveChanges,
            Changes = diff.Changes,
            HasConfigChanges = configChanges.Count > 0,
            ConfigChanges = configChanges
        };
    }

    private async Task<PageConfig?> LoadPublishedConfigAsync(LcPage page, CancellationToken ct)
    {
        if (page.PublishedVersion <= 0)
        {
            return null;
        }

        var publishedVersion = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion && !v.IsDeleted)
            .FirstAsync(ct)
            ?? await db.Queryable<LcPageVersion>()
                .Where(v => v.PageId == page.Id && !v.IsDeleted)
                .OrderByDescending(v => v.Version)
                .FirstAsync(ct);

        if (publishedVersion is null || string.IsNullOrWhiteSpace(publishedVersion.ConfigJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PageConfig>(publishedVersion.ConfigJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<PublishOutcome> PublishAsync(
        long pageId,
        PublishPageRequest request,
        CancellationToken ct = default)
    {
        var page = await LoadPageAsync(pageId, ct);
        var (config, diff) = await PreparePublishPlanAsync(page, ct);

        if (diff.HasDestructiveChanges && !request.ConfirmDestructive)
        {
            return PublishOutcome.NeedConfirmation(diff.Changes);
        }

        var now = DateTime.UtcNow;
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var newVersion = page.PublishedVersion + 1;
        var ddlJson = JsonSerializer.Serialize(diff.Changes, AdminJsonOptions.Default);
        var canonicalConfigJson = JsonSerializer.Serialize(config, AdminJsonOptions.Default);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            // 1. 执行 DDL（建表 / 改列 / SQLite 重建表；system 模式仅对 ext_* 扩展列执行）
            await ddlExecutor.ExecuteAsync(db, diff, ct);

            // 2. 同步 lc_table 与 lc_column 元数据
            await SyncMetadataAsync(page.Id, page.TenantId, diff, ct);

            // 3. 写入 lc_page_version 快照
            var versionEntity = new LcPageVersion
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = page.TenantId,
                PageId = page.Id,
                Version = newVersion,
                ConfigJson = canonicalConfigJson,
                DdlJson = ddlJson,
                PublishedBy = currentUser.UserId ?? 0,
                PublishedAt = now
            };
            await db.Insertable(versionEntity).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            // 4. 创建或同步 sys_menu 菜单与按钮权限
            var menuId = await SyncMenuAndPermissionsAsync(
                page,
                config,
                tenantId,
                now,
                ct);

            // 5. 更新 lc_page 状态与版本号
            page.Status = LcPageStatus.Published;
            page.PublishedVersion = newVersion;
            page.PublishedAt = now;
            page.MenuId = menuId;

            await db.Updateable(page)
                .UpdateColumns(p => new
                {
                    p.Status,
                    p.PublishedVersion,
                    p.PublishedAt,
                    p.MenuId,
                    p.UpdatedAt,
                    p.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        });

        PermissionCacheKeys.BumpGlobalVersion(cache);
        if (tenantId > 0)
        {
            PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        }

        return PublishOutcome.Succeeded(PageConfigService.ToDto(page), diff.Changes);
    }

    private async Task<(PageConfig Config, DdlDiffResult Diff)> PreparePublishPlanAsync(
        LcPage page,
        CancellationToken ct)
    {
        var compiled = PageConfigValidator.ParseValidateAndCompile(page.DraftJson, out var config);
        var (existingTables, existingColumns, previouslyHadAudit) = await LoadExistingMetaAsync(page.Id, ct);

        if (string.Equals(config.Basic.Storage, "system", StringComparison.Ordinal))
        {
            if (systemSourceRegistry is null)
            {
                throw new BizException("系统表数据源注册表未配置，无法发布绑定系统表页面");
            }

            var sourceCode = config.Basic.SystemSource?.Trim() ?? string.Empty;
            var systemSource = systemSourceRegistry.GetSource(sourceCode)
                ?? throw new BizException($"绑定的系统数据源 '{sourceCode}' 不存在");

            var sysErrors = PageConfigValidator.ValidateAgainstSystemSource(config, systemSource);
            if (sysErrors.Count > 0)
            {
                throw PageConfigValidator.ToValidationException(sysErrors);
            }

            var sysDiff = DdlDiffCalculator.CalculateSystemBindingDiff(config, systemSource, existingTables, existingColumns);
            return (config, sysDiff);
        }

        var autoDiff = DdlDiffCalculator.Calculate(compiled, existingTables, existingColumns, previouslyHadAudit);
        return (config, autoDiff);
    }

    private async Task<LcPage> LoadPageAsync(long pageId, CancellationToken ct)
        => await db.Queryable<LcPage>()
               .Where(p => p.Id == pageId)
               .FirstAsync(ct)
           ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<(List<LcTable> Tables, List<LcColumn> Columns, bool PreviouslyHadAudit)> LoadExistingMetaAsync(
        long pageId,
        CancellationToken ct)
    {
        var tables = await db.Queryable<LcTable>()
            .Where(t => t.PageId == pageId)
            .ToListAsync(ct);

        var latestVersion = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == pageId)
            .OrderByDescending(v => v.Version)
            .FirstAsync(ct);

        var previouslyHadAudit = false;
        if (latestVersion is not null && !string.IsNullOrWhiteSpace(latestVersion.ConfigJson))
        {
            try
            {
                var prevCfg = JsonSerializer.Deserialize<PageConfig>(latestVersion.ConfigJson, JsonOptions);
                previouslyHadAudit = string.Equals(prevCfg?.Basic?.Audit, "confirmAudit", StringComparison.Ordinal);
            }
            catch (JsonException)
            {
                previouslyHadAudit = false;
            }
        }

        if (tables.Count == 0)
            return (tables, [], previouslyHadAudit);

        var tableIds = tables.Select(t => t.Id).ToList();
        var columns = await db.Queryable<LcColumn>()
            .Where(c => tableIds.Contains(c.TableId))
            .ToListAsync(ct);

        return (tables, columns, previouslyHadAudit);
    }

    private async Task SyncMetadataAsync(long pageId, long tenantId, DdlDiffResult diff, CancellationToken ct)
    {
        foreach (var tablePlan in diff.TablePlans)
        {
            if (tablePlan.Action == TableDdlAction.CreateTable
                || (tablePlan.IsSystemTable && tablePlan.ExistingTable is null))
            {
                var table = new LcTable
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    PageId = pageId,
                    Role = tablePlan.Role,
                    Code = tablePlan.Code,
                    PhysicalName = tablePlan.PhysicalName,
                    Name = tablePlan.Name,
                    Sort = tablePlan.Sort,
                    Status = LcMetaStatus.Active
                };
                await db.Insertable(table).EnableDiffLogEvent().ExecuteCommandAsync(ct);

                var cols = tablePlan.Columns
                    .Where(c => c.Target is not null)
                    .Select(c => BuildNewColumnEntity(tenantId, table.Id, c.Target!))
                    .ToList();

                if (cols.Count > 0)
                {
                    await db.Insertable(cols).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }

                continue;
            }

            if (tablePlan.ExistingTable is null)
                continue;

            var existingTable = tablePlan.ExistingTable;
            if (tablePlan.Action == TableDdlAction.DisableTable)
            {
                existingTable.Status = LcMetaStatus.Disabled;
                await db.Updateable(existingTable)
                    .UpdateColumns(t => new { t.Status, t.UpdatedAt, t.UpdatedBy })
                    .EnableDiffLogEvent()
                    .ExecuteCommandAsync(ct);

                foreach (var colPlan in tablePlan.Columns.Where(c => c.Existing is not null && c.Existing.Status == LcMetaStatus.Active))
                {
                    var col = colPlan.Existing!;
                    col.Status = LcMetaStatus.Disabled;
                    await db.Updateable(col)
                        .UpdateColumns(c => new { c.Status, c.UpdatedAt, c.UpdatedBy })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }

                continue;
            }

            existingTable.Status = LcMetaStatus.Active;
            existingTable.Name = tablePlan.Name;
            existingTable.Sort = tablePlan.Sort;
            await db.Updateable(existingTable)
                .UpdateColumns(t => new { t.Status, t.Name, t.Sort, t.UpdatedAt, t.UpdatedBy })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            var newColsToInsert = new List<LcColumn>();
            foreach (var colPlan in tablePlan.Columns)
            {
                if (colPlan.Action == ColumnDdlAction.Add && colPlan.Target is not null)
                {
                    newColsToInsert.Add(BuildNewColumnEntity(tenantId, existingTable.Id, colPlan.Target));
                }
                else if (colPlan.Action == ColumnDdlAction.Disable && colPlan.Existing is not null)
                {
                    var col = colPlan.Existing;
                    col.Status = LcMetaStatus.Disabled;
                    await db.Updateable(col)
                        .UpdateColumns(c => new { c.Status, c.UpdatedAt, c.UpdatedBy })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }
                else if (colPlan.Target is not null && colPlan.Existing is not null)
                {
                    var col = colPlan.Existing;
                    var target = colPlan.Target;
                    col.Status = LcMetaStatus.Active;
                    col.Name = target.Name;
                    col.DataType = target.DataType;
                    col.Length = target.Length;
                    col.Precision = target.Precision;
                    col.Scale = target.Scale;
                    col.Required = target.Required;
                    col.Unique = target.Unique;
                    col.DefaultValue = target.DefaultValue;
                    col.DictCode = target.DictCode;
                    col.Sort = target.Sort;

                    await db.Updateable(col)
                        .UpdateColumns(c => new
                        {
                            c.Status,
                            c.Name,
                            c.DataType,
                            c.Length,
                            c.Precision,
                            c.Scale,
                            c.Required,
                            c.Unique,
                            c.DefaultValue,
                            c.DictCode,
                            c.Sort,
                            c.UpdatedAt,
                            c.UpdatedBy
                        })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }
            }

            if (newColsToInsert.Count > 0)
            {
                await db.Insertable(newColsToInsert).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        }
    }

    private static LcColumn BuildNewColumnEntity(long tenantId, long tableId, CompiledColumnMeta target) => new()
    {
        Id = SnowFlakeSingle.Instance.NextId(),
        TenantId = tenantId,
        TableId = tableId,
        Code = target.Code,
        Name = target.Name,
        DataType = target.DataType,
        Length = target.Length,
        Precision = target.Precision,
        Scale = target.Scale,
        Required = target.Required,
        Unique = target.Unique,
        DefaultValue = target.DefaultValue,
        DictCode = target.DictCode,
        Status = LcMetaStatus.Active,
        Sort = target.Sort
    };

    private async Task<long> SyncMenuAndPermissionsAsync(
        LcPage page,
        PageConfig config,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var requestedParentId = ParseParentMenuId(config.Menu?.ParentId);
        var parentMenuId = await ResolveParentMenuIdAsync(requestedParentId, tenantId, ct);
        var menuClient = ParseMenuClient(config.Menu?.Client);
        var menuIcon = string.IsNullOrWhiteSpace(config.Menu?.Icon) ? "TableOutlined" : config.Menu.Icon.Trim();

        SysMenu? menu = null;
        if (page.MenuId.HasValue)
        {
            menu = await db.Queryable<SysMenu>()
                .Where(m => m.Id == page.MenuId.Value && !m.IsDeleted)
                .FirstAsync(ct);
        }

        var selectPermCode = $"lc:{page.Code}:{PermissionActions.Select}";
        var newlyCreatedMenuIds = new List<long>();
        if (menu is null)
        {
            var permConflict = await db.Queryable<SysMenu>()
                .AnyAsync(m => !m.IsDeleted && m.PermissionCode == selectPermCode && m.LowCodeFormId != page.Id, ct);
            if (permConflict)
            {
                throw new BizException($"菜单权限标识 '{selectPermCode}' 已存在");
            }

            var menuSort = config.Menu?.Sort > 0
                ? config.Menu.Sort
                : ((await db.Queryable<SysMenu>()
                    .Where(m => m.ParentId == parentMenuId && !m.IsDeleted)
                    .MaxAsync(m => (int?)m.Sort) ?? 0) + 1);

            menu = new SysMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                ParentId = parentMenuId,
                Type = MenuType.Menu,
                Title = page.Name,
                Path = $"/lc/{page.Code}",
                Component = "lowcode/runtime",
                Icon = menuIcon,
                PermissionCode = selectPermCode,
                Sort = menuSort,
                Visible = true,
                KeepAlive = false,
                LowCodeFormId = page.Id,
                Client = menuClient,
                CreatedAt = now,
                UpdatedAt = now
            };

            await db.Insertable(menu).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            newlyCreatedMenuIds.Add(menu.Id);
        }
        else
        {
            menu.ParentId = parentMenuId;
            menu.Title = page.Name;
            menu.Path = $"/lc/{page.Code}";
            menu.Component = "lowcode/runtime";
            menu.Icon = menuIcon;
            menu.PermissionCode = selectPermCode;
            menu.Client = menuClient;
            if (config.Menu is not null)
            {
                menu.Sort = config.Menu.Sort;
            }

            await db.Updateable(menu)
                .UpdateColumns(m => new
                {
                    m.ParentId,
                    m.Title,
                    m.Path,
                    m.Component,
                    m.Icon,
                    m.PermissionCode,
                    m.Sort,
                    m.Client,
                    m.UpdatedAt,
                    m.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        }

        // 动态计算期望的子按钮权限码列表，并执行增/改/删同步
        var desiredButtons = BuildDesiredButtons(page.Code, config);
        var desiredByCode = desiredButtons.ToDictionary(b => b.PermissionCode, StringComparer.Ordinal);

        var existingButtons = await db.Queryable<SysMenu>()
            .Where(m => m.ParentId == menu.Id && m.Type == MenuType.Button && !m.IsDeleted)
            .ToListAsync(ct);

        var existingByCode = new Dictionary<string, SysMenu>(StringComparer.Ordinal);
        var obsoleteButtonIds = new List<long>();
        var obsoleteStandardButtonIds = new List<long>();
        var isSystemStorage = string.Equals(config.Basic?.Storage?.Trim(), "system", StringComparison.OrdinalIgnoreCase);

        foreach (var btn in existingButtons)
        {
            var isActionPermission = !string.IsNullOrWhiteSpace(btn.PermissionCode)
                && btn.PermissionCode.Contains(":action:", StringComparison.Ordinal);

            if (string.IsNullOrWhiteSpace(btn.PermissionCode) || !desiredByCode.ContainsKey(btn.PermissionCode))
            {
                // 系统内置页面重发布时保留种子预置的领域自定义动作按钮（如 lc:{page}:action:*），避免被设计器同步删除
                if (isSystemStorage && isActionPermission)
                {
                    continue;
                }

                obsoleteButtonIds.Add(btn.Id);
                if (!isActionPermission)
                {
                    obsoleteStandardButtonIds.Add(btn.Id);
                }
            }
            else
            {
                existingByCode[btn.PermissionCode] = btn;
            }
        }

        if (obsoleteButtonIds.Count > 0)
        {
            // 软删除已失效按钮菜单使其不再出现；对独立权限码 lc:{page}:action:{code} 保留已有角色/租户授权记录以便追溯（Spec §7.6）
            await db.SoftDeleteAsync<SysMenu>(m => obsoleteButtonIds.Contains(m.Id), currentUser.UserId);
            if (obsoleteStandardButtonIds.Count > 0)
            {
                using (db.WithoutTenantFilter())
                {
                    await db.SoftDeleteAsync<SysTenantMenu>(tm => obsoleteStandardButtonIds.Contains(tm.MenuId), currentUser.UserId);
                    await db.SoftDeleteAsync<SysRoleMenu>(rm => obsoleteStandardButtonIds.Contains(rm.MenuId), currentUser.UserId);
                }
            }
        }

        var buttonsToInsert = new List<SysMenu>();
        foreach (var desired in desiredButtons)
        {
            if (existingByCode.TryGetValue(desired.PermissionCode, out var existingBtn))
            {
                if (existingBtn.Title != desired.Title || existingBtn.Sort != desired.Sort || existingBtn.Client != menuClient)
                {
                    existingBtn.Title = desired.Title;
                    existingBtn.Sort = desired.Sort;
                    existingBtn.Client = menuClient;
                    await db.Updateable(existingBtn)
                        .UpdateColumns(m => new { m.Title, m.Sort, m.Client, m.UpdatedAt, m.UpdatedBy })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }
            }
            else
            {
                var newBtn = BuildButtonMenu(
                    menu.Id,
                    page.Id,
                    desired.Title,
                    desired.PermissionCode,
                    desired.Sort,
                    menuClient,
                    now);
                buttonsToInsert.Add(newBtn);
            }
        }

        if (buttonsToInsert.Count > 0)
        {
            await db.Insertable(buttonsToInsert).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            newlyCreatedMenuIds.AddRange(buttonsToInsert.Select(b => b.Id));
        }

        if (tenantId > 0 && newlyCreatedMenuIds.Count > 0)
        {
            await GrantMenusToTenantAndAdminRolesAsync(tenantId, newlyCreatedMenuIds, now, ct);
        }

        return menu.Id;
    }

    private static List<(string Title, string PermissionCode, int Sort)> BuildDesiredButtons(
        string pageCode,
        PageConfig config)
    {
        var result = new List<(string Title, string PermissionCode, int Sort)>();
        var sort = 1;

        var actions = config.Actions ?? [];
        var enabledStandardActions = new HashSet<string>(StringComparer.Ordinal);
        var standaloneActions = new List<(string Code, string Label)>();
        var seenStandaloneCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var action in actions)
        {
            if (!action.Enabled)
                continue;

            var permAction = ResolveActionPermission(action);
            if (!string.Equals(permAction, PermissionActions.Select, StringComparison.Ordinal))
            {
                enabledStandardActions.Add(permAction);
            }

            if (action.Standalone && !string.IsNullOrWhiteSpace(action.Code))
            {
                var trimmedCode = action.Code.Trim();
                if (seenStandaloneCodes.Add(trimmedCode))
                {
                    var label = string.IsNullOrWhiteSpace(action.Label) ? trimmedCode : action.Label.Trim();
                    standaloneActions.Add((trimmedCode, label));
                }
            }
        }

        foreach (var (actionKey, title) in StandardButtonOrder)
        {
            if (enabledStandardActions.Contains(actionKey))
            {
                result.Add((title, $"lc:{pageCode}:{actionKey}", sort++));
            }
        }

        foreach (var (code, label) in standaloneActions)
        {
            result.Add((label, $"lc:{pageCode}:action:{code}", sort++));
        }

        return result;
    }

    private static string ResolveActionPermission(PageActionConfig action)
    {
        if (!string.IsNullOrWhiteSpace(action.Permission)
            && PermissionActions.IsStandardAction(action.Permission))
        {
            return action.Permission.Trim().ToLowerInvariant();
        }

        return action.Handler?.Trim() switch
        {
            "builtin.new" => PermissionActions.Create,
            "builtin.edit" => PermissionActions.Update,
            "builtin.view" or "builtin.trace" => PermissionActions.Select,
            "builtin.delete" => PermissionActions.Delete,
            "builtin.import" => PermissionActions.Import,
            "builtin.export" => PermissionActions.Export,
            "builtin.flow.confirm"
                or "builtin.flow.audit"
                or "builtin.flow.reject"
                or "builtin.flow.close"
                or "builtin.flow.reopen" => PermissionActions.Audit,
            "builtin.flow.unconfirm"
                or "builtin.flow.unaudit"
                or "builtin.revokeLine" => PermissionActions.Unaudit,
            _ => PermissionActions.Other
        };
    }

    private static long? ParseParentMenuId(string? parentId)
    {
        if (string.IsNullOrWhiteSpace(parentId))
            return null;

        return long.TryParse(parentId.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : null;
    }

    private static MenuClient ParseMenuClient(string? client) => client?.Trim().ToLowerInvariant() switch
    {
        "web" => MenuClient.Web,
        "mobile" => MenuClient.Mobile,
        _ => MenuClient.All
    };

    private async Task<long> ResolveParentMenuIdAsync(
        long? requestedParentMenuId,
        long tenantId,
        CancellationToken ct)
    {
        if (requestedParentMenuId.HasValue && requestedParentMenuId.Value > 0)
        {
            var parent = await db.Queryable<SysMenu>()
                .Where(m => m.Id == requestedParentMenuId.Value && !m.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的上级菜单不存在");

            if (parent.Type == MenuType.Button)
                throw new BizException("不能将页面发布到按钮类型菜单下");

            if (!currentUser.IsSuperAdmin && tenantId > 0)
            {
                using (db.WithoutTenantFilter())
                {
                    var hasAccess = await db.Queryable<SysTenantMenu>()
                        .AnyAsync(tm => tm.TenantId == tenantId && tm.MenuId == parent.Id && !tm.IsDeleted, ct);
                    if (!hasAccess)
                        throw new BizException("当前租户无权使用指定的上级菜单");
                }
            }

            return parent.Id;
        }

        var defaultLowCodeDir = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && (m.Path == "/lc" || m.Title == "低代码平台"))
            .OrderBy(m => m.Sort)
            .FirstAsync(ct);

        return defaultLowCodeDir?.Id ?? 0;
    }

    private async Task GrantMenusToTenantAndAdminRolesAsync(
        long tenantId,
        IReadOnlyList<long> menuIds,
        DateTime now,
        CancellationToken ct)
    {
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existingTenantMenus = (await db.Queryable<SysTenantMenu>()
                    .Where(tm => tm.TenantId == tenantId && menuIds.Contains(tm.MenuId) && !tm.IsDeleted)
                    .Select(tm => tm.MenuId)
                    .ToListAsync(ct))
                .ToHashSet();

            var tenantGrants = menuIds
                .Where(id => !existingTenantMenus.Contains(id))
                .Select(id => new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    MenuId = id,
                    CreatedAt = now,
                    UpdatedAt = now
                })
                .ToList();

            if (tenantGrants.Count > 0)
            {
                await db.Insertable(tenantGrants).ExecuteCommandAsync(ct);
            }

            var tenantAdminUserIds = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && u.IsTenantAdmin && !u.IsDeleted)
                .Select(u => u.Id)
                .ToListAsync(ct);

            var roleIdsFromAdmins = tenantAdminUserIds.Count > 0
                ? await db.Queryable<SysUserRole>()
                    .Where(ur => ur.TenantId == tenantId && tenantAdminUserIds.Contains(ur.UserId) && !ur.IsDeleted)
                    .Select(ur => ur.RoleId)
                    .ToListAsync(ct)
                : [];

            var namedAdminRoleIds = await db.Queryable<SysRole>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted
                            && (r.Code == "admin" || r.Code == "tenant_admin"))
                .Select(r => r.Id)
                .ToListAsync(ct);

            var adminRoleIds = roleIdsFromAdmins
                .Concat(namedAdminRoleIds)
                .Distinct()
                .ToList();

            if (adminRoleIds.Count == 0)
                return;

            var existingRoleMenus = await db.Queryable<SysRoleMenu>()
                .Where(rm => rm.TenantId == tenantId
                             && adminRoleIds.Contains(rm.RoleId)
                             && menuIds.Contains(rm.MenuId)
                             && !rm.IsDeleted)
                .Select(rm => new { rm.RoleId, rm.MenuId })
                .ToListAsync(ct);

            var existingSet = existingRoleMenus
                .Select(x => (x.RoleId, x.MenuId))
                .ToHashSet();

            var roleGrants = new List<SysRoleMenu>();
            foreach (var roleId in adminRoleIds)
            {
                foreach (var menuId in menuIds)
                {
                    if (!existingSet.Contains((roleId, menuId)))
                    {
                        roleGrants.Add(new SysRoleMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            RoleId = roleId,
                            MenuId = menuId,
                            CreatedAt = now,
                            UpdatedAt = now
                        });
                    }
                }
            }

            if (roleGrants.Count > 0)
            {
                await db.Insertable(roleGrants).ExecuteCommandAsync(ct);
            }
        }
    }

    private static SysMenu BuildButtonMenu(
        long parentId,
        long pageId,
        string title,
        string permissionCode,
        int sort,
        MenuClient client,
        DateTime now) => new()
    {
        Id = SnowFlakeSingle.Instance.NextId(),
        ParentId = parentId,
        Type = MenuType.Button,
        Title = title,
        Path = null,
        Component = null,
        Icon = null,
        PermissionCode = permissionCode,
        Sort = sort,
        Visible = false,
        KeepAlive = false,
        LowCodeFormId = pageId,
        Client = client,
        CreatedAt = now,
        UpdatedAt = now
    };
}
