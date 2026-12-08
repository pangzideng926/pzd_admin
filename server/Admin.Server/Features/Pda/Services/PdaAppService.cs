using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda.Dtos;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Picking.Services;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Purchase.Gates;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Services;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Pda.Services;

/// <summary>
/// WP12 PDA 薄层应用服务（Spec §13）：
/// 100% 委派通用单据内核、扫码解析、条码/容器服务、库存查询、任务与参数中心，不重写核心仓储规则。
/// </summary>
public sealed partial class PdaAppService(
    ISqlSugarClient db,
    IDocTypeRegistry docTypeRegistry,
    IDocumentCommands documentCommands,
    IScanResolverService scanResolver,
    IBarcodeGenerationService barcodeGeneration,
    IBarcodeOperationService barcodeOperation,
    IContainerService containerService,
    IInventoryQueryService inventoryQuery,
    ITaskService taskService,
    IParamResolver paramResolver,
    IPermissionProvider permissionProvider,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    PdaIdempotencyService idempotencyService,
    PdaBizDedupService bizDedupService,
    ITransitionExecutionService? transitionExecutionService = null,
    IDataScopeContext? dataScopeContext = null,
    IPickingService? pickingService = null,
    IPutawayStrategyService? putawayStrategyService = null,
    IReplenishmentService? replenishmentService = null)
{
    public const int MaxManualUnitGenerateQty = 500;

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex SafeSqlIdentRegex();

    public async Task<PdaBootstrapDto> GetBootstrapAsync(CancellationToken ct = default)
    {
        var (tenantId, userId) = RequireActor();

        SysUser user;
        IReadOnlySet<string> permsSet;
        List<MenuTreeNodeDto> menus;
        bool enableMes;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("用户不存在", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

            enableMes = await MesFeatureGuard.IsTenantMesEnabledAsync(db, tenantId, ct);
            permsSet = await permissionProvider.GetPermissionsAsync(user.Id, tenantId, ct);
            menus = await LoadMobileMenusAsync(user, tenantId, enableMes, ct);
        }

        var taskCount = await taskService.GetMyCountAsync(ct);

        var docAutoAudit = await ReadParamWithFallbackAsync("doc.auto_audit", false, ct);
        var fifoLevel = await ReadParamWithFallbackAsync("inv.fifo_level", "none", ct);
        var recountThreshold = await ReadParamWithFallbackAsync("stocktake.recount_threshold", 0m, ct);
        var scrapPdaRequireApproval = await ReadParamWithFallbackAsync(InventoryParamKeys.ScrapPdaRequireApproval, false, ct);
        var stocktakeBlindCount = await ReadParamWithFallbackAsync(StocktakeParamKeys.BlindCount, false, ct);

        return new PdaBootstrapDto
        {
            User = new UserProfileDto(
                user.Id,
                user.TenantId,
                user.OrgId == 0 ? null : user.OrgId,
                user.Account,
                user.Name,
                user.Phone,
                user.Email,
                user.Status,
                user.IsSuperAdmin,
                user.IsTenantAdmin),
            Permissions = permsSet.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
            Menus = menus,
            FeatureGroups = BuildFeatureGroups(user, permsSet),
            MyTodoCount = taskCount.Count,
            TaskCount = taskCount,
            Params = new PdaSystemParamsDto
            {
                DocAutoAudit = docAutoAudit,
                InvFifoLevel = string.IsNullOrWhiteSpace(fifoLevel) ? "none" : fifoLevel,
                StocktakeRecountThreshold = recountThreshold,
                ScrapPdaRequireApproval = scrapPdaRequireApproval,
                StocktakeBlindCount = stocktakeBlindCount
            },
            EnableMes = enableMes,
            TodoCounts = await CountTodoBadgesAsync(tenantId, ct)
        };
    }

    /// <summary>首页角标：按单据头表统计未完成待作业。单表失败不影响启动。</summary>
    private async Task<Dictionary<string, int>> CountTodoBadgesAsync(long tenantId, CancellationToken ct)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in docTypeRegistry.GetAll())
        {
            try
            {
                var count = await CountHeaderTodosAsync(def, tenantId, ct);
                if (count > 0)
                {
                    counts[def.Code] = count;
                }
            }
            catch (Exception)
            {
                // 个别单据表缺列时跳过
            }
        }

        void Alias(string from, string to)
        {
            if (counts.TryGetValue(from, out var value))
            {
                counts[to] = value;
            }
        }

        Alias("wms_pick_list", "picking");
        Alias("stk_plan", "stocktake");
        Alias("oth_in", "oth_in_apply");
        Alias("oth_out", "oth_out_apply");
        Alias("qm_stage_inspection", "stage_inspection");
        return counts;
    }

    private async Task<int> CountHeaderTodosAsync(DocTypeDefinition def, long tenantId, CancellationToken ct)
    {
        var headerTable = def.Tables.HeaderTable;
        if (!SafeSqlIdentRegex().IsMatch(headerTable) || !db.DbMaintenance.IsAnyTable(headerTable, false))
        {
            return 0;
        }

        var cols = db.DbMaintenance.GetColumnInfosByTableName(headerTable, false);
        bool Has(string name) => cols.Any(c => string.Equals(c.DbColumnName, name, StringComparison.OrdinalIgnoreCase));
        if (!Has("tenant_id") || !Has("doc_status"))
        {
            return 0;
        }

        var includeDrafts = def.Code is "pur_receive" or "pur_iqc" or "pur_receipt" or "pur_temp_receipt"
            or "pur_return" or "sal_delivery" or "sal_return" or "oth_in" or "oth_out" or "inv_scrap"
            or "inv_move" or "stk_adjust";
        var isStocktakeDiff = string.Equals(def.Code, StocktakeDocTypes.Diff, StringComparison.OrdinalIgnoreCase);
        var statusFilter = isStocktakeDiff
            ? $"\"doc_status\" IN ({DocStatuses.Draft}, {DocStatuses.Confirmed})"
            : includeDrafts
                ? $"\"doc_status\" IN ({DocStatuses.Draft}, {DocStatuses.Confirmed}, {DocStatuses.Audited})"
                : $"\"doc_status\" = {DocStatuses.Audited}";
        var deleted = Has("is_deleted") ? " AND \"is_deleted\" = 0" : string.Empty;
        var progress = Has("progress") ? " AND \"progress\" != @completed" : string.Empty;
        var sql = $"SELECT COUNT(1) FROM \"{headerTable}\" WHERE \"tenant_id\" = @tenantId{deleted} AND {statusFilter}{progress}";
        var scalar = await db.Ado.GetScalarAsync(
            sql,
            new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@completed", DocProgresses.Completed),
            });
        return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
    }

    public Task<PdaRequestStatusDto> GetRequestStatusAsync(string key, CancellationToken ct = default)
        => idempotencyService.GetRequestStatusAsync(key, ct);

    public async Task<PdaScanCheckResultDto> ScanAsync(PdaScanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireActor();

        var raw = request.GetEffectiveValue();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new BizException("扫码内容不能为空", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var effectiveDocTypePre = request.GetEffectiveDocType();
        var resolved = await scanResolver.ResolveAsync(raw, request.WarehouseId, ct);
        if (!resolved.Matched)
        {
            if (string.Equals(effectiveDocTypePre, "sal_delivery", StringComparison.OrdinalIgnoreCase))
            {
                var lotMatch = await TryBuildLotScanResultAsync(raw, request, ct);
                if (lotMatch is not null)
                {
                    return lotMatch;
                }
            }

            return new PdaScanCheckResultDto
            {
                Valid = false,
                Matched = false,
                ErrorCode = "unknown",
                Reason = "未识别的条码、容器、物料、仓库或库位编码",
                Guidance = ResolveErrorGuidance("unknown"),
                RawValue = resolved.RawValue,
                Kind = ScanResolveKinds.Unknown
            };
        }

        // 1. 同单容器码重复扫入预检
        if (string.Equals(resolved.Kind, ScanResolveKinds.Container, StringComparison.OrdinalIgnoreCase)
            && resolved.Container is not null
            && request.AlreadyScannedContainers is { Count: > 0 }
            && request.AlreadyScannedContainers.Any(c =>
                !string.IsNullOrWhiteSpace(c)
                && string.Equals(c.Trim(), resolved.Container.Code, StringComparison.OrdinalIgnoreCase)))
        {
            return BuildInvalidScan(
                resolved,
                "duplicate_container",
                $"容器码「{resolved.Container.Code}」在同一张单据中只能扫入一次");
        }

        // 2. 同单条码重复扫描预检
        if (resolved.Barcode is not null
            && request.AlreadyScannedBarcodes is { Count: > 0 }
            && request.AlreadyScannedBarcodes.Any(b =>
                !string.IsNullOrWhiteSpace(b)
                && string.Equals(b.Trim(), resolved.Barcode.Code, StringComparison.OrdinalIgnoreCase)))
        {
            return BuildInvalidScan(
                resolved,
                "duplicate_barcode",
                $"条码「{resolved.Barcode.Code}」已在本单扫描，请勿重复作业");
        }

        var effectiveDocType = request.GetEffectiveDocType();
        var effectiveDocId = request.GetEffectiveDocumentId();
        var isQueryOnly = string.Equals(request.Scene?.Trim(), "query", StringComparison.OrdinalIgnoreCase);

        // 3. 解析预期物料集合与预期批号
        var (expectedMaterialIds, expectedLotNo) = await ResolveExpectedMaterialContextAsync(request, ct);

        if (string.Equals(resolved.Kind, ScanResolveKinds.Container, StringComparison.OrdinalIgnoreCase))
        {
            if (resolved.Container is not null
                && string.Equals(resolved.Container.Status, ContainerStatuses.Disabled, StringComparison.OrdinalIgnoreCase))
            {
                return BuildInvalidScan(resolved, "container_disabled", $"容器「{resolved.Container.Code}」已停用，不能扫入");
            }

            if (resolved.Container is { IsHeld: true })
            {
                return BuildInvalidScan(resolved, "container_held", $"容器「{resolved.Container.Code}」已挂起（原因：{resolved.Container.HoldReason}）");
            }

            if ((expectedMaterialIds.Count > 0 || !string.IsNullOrWhiteSpace(effectiveDocType))
                && resolved.ExpandedBarcodes.Count == 0)
            {
                return BuildInvalidScan(resolved, "empty_container", $"容器「{resolved.Container?.Code ?? raw}」为空，没有可核对的物料条码");
            }
        }

        // 3b. 作业场景下校验条码生效状态（作废/挂起）与流转状态
        if (!isQueryOnly)
        {
            var statusCheckBarcodes = string.Equals(resolved.Kind, ScanResolveKinds.Container, StringComparison.OrdinalIgnoreCase)
                ? resolved.ExpandedBarcodes
                : resolved.Barcode is not null
                    ? (IReadOnlyList<BcBarcodeDto>)[resolved.Barcode]
                    : [];

            foreach (var bc in statusCheckBarcodes)
            {
                if (!string.Equals(bc.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    return BuildInvalidScan(resolved, "barcode_void", $"条码「{bc.Code}」已作废，不允许作业");
                }

                if (bc.IsHeld)
                {
                    return BuildInvalidScan(resolved, "barcode_held", $"条码「{bc.Code}」已挂起（原因：{bc.HoldReason}）");
                }

                if (!string.IsNullOrWhiteSpace(effectiveDocType))
                {
                    var flowError = CheckBarcodeFlowStatusForOperation(bc, effectiveDocType, request.Scene);
                    if (flowError is not null)
                    {
                        return BuildInvalidScan(resolved, "barcode_flow_status_invalid", flowError);
                    }
                }
            }
        }

        // 3c. 作业场景下校验仓库与库位启用/冻结状态
        if (!isQueryOnly)
        {
            if (string.Equals(resolved.Kind, ScanResolveKinds.Warehouse, StringComparison.OrdinalIgnoreCase)
                && resolved.Warehouse is not null
                && resolved.Warehouse.Status != MasterDataStatus.Enabled)
            {
                return BuildInvalidScan(
                    resolved,
                    "warehouse_disabled",
                    $"仓库「{resolved.Warehouse.Code} - {resolved.Warehouse.Name}」已停用，不允许作业");
            }

            if (string.Equals(resolved.Kind, ScanResolveKinds.Location, StringComparison.OrdinalIgnoreCase)
                && resolved.Location is not null)
            {
                if (resolved.Location.Status != MasterDataStatus.Enabled)
                {
                    return BuildInvalidScan(
                        resolved,
                        "location_disabled",
                        $"库位「{resolved.Location.Code}（{resolved.Location.Name}）」已停用，不允许作业");
                }

                if (resolved.Location.IsFrozen)
                {
                    return BuildInvalidScan(
                        resolved,
                        "location_frozen",
                        $"库位「{resolved.Location.Code}（{resolved.Location.Name}）」已冻结，不允许收发作业");
                }
            }
        }

        var isItemOrBarcodeScan = !string.Equals(resolved.Kind, ScanResolveKinds.Warehouse, StringComparison.OrdinalIgnoreCase)
                                  && !string.Equals(resolved.Kind, ScanResolveKinds.Location, StringComparison.OrdinalIgnoreCase)
                                  && !string.Equals(resolved.Kind, ScanResolveKinds.Document, StringComparison.OrdinalIgnoreCase);

        // 4. 校验物料是否匹配（仓库/库位/单据扫码不参与物料约束）
        if (isItemOrBarcodeScan && expectedMaterialIds.Count > 0)
        {
            var mismatchReason = await CheckExpectedMaterialMismatchAsync(resolved, expectedMaterialIds, ct);
            if (mismatchReason is not null)
            {
                return BuildInvalidScan(resolved, "material_mismatch", mismatchReason);
            }
        }

        // 4b. 暂收入库扫码预检：立即拦截需检/严控物料 (#108)
        if (isItemOrBarcodeScan
            && string.Equals(effectiveDocType, PurchaseDocTypes.TempReceipt, StringComparison.OrdinalIgnoreCase))
        {
            var inspectRequiredReason = await CheckTempReceiptInspectRequiredAsync(request, resolved, ct);
            if (inspectRequiredReason is not null)
            {
                return BuildInvalidScan(resolved, "inspect_required", inspectRequiredReason);
            }
        }

        // 4c. 出库/移库/报废/领料类作业禁止对批次或单品管控物料扫描纯物料码 (#134)
        if (!isQueryOnly
            && IsOutboundLotOrUnitRequiredDocType(effectiveDocType)
            && string.Equals(resolved.Kind, ScanResolveKinds.Material, StringComparison.OrdinalIgnoreCase)
            && resolved.Material is not null)
        {
            var controlType = MaterialControlTypes.Normalize(resolved.Material.ControlType);
            if (string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
                || string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase))
            {
                var isLot = string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase);
                var errorCode = isLot ? "lot_required" : "unit_barcode_required";
                var reason = $"物料「{resolved.Material.Code} {resolved.Material.Name}」为{(isLot ? "批次" : "单品")}管控物料，出库/领料不能扫纯物料码，请扫描具体{(isLot ? "批次标签/批号或点击「选批出库」" : "单品条码")}";
                return BuildInvalidScan(resolved, errorCode, reason);
            }
        }

        // 5. 校验批号是否匹配
        if (isItemOrBarcodeScan && !string.IsNullOrWhiteSpace(expectedLotNo))
        {
            var lotMismatch = CheckExpectedLotMismatch(resolved, expectedLotNo);
            if (lotMismatch is not null)
            {
                return BuildInvalidScan(resolved, "lot_mismatch", lotMismatch);
            }
        }

        // 6. 校验暂收/入库跨未完成单据条码占用冲突
        if (isItemOrBarcodeScan && PdaBizDedupService.IsPurchaseDedupDocType(effectiveDocType))
        {
            var conflict = await CheckPurchaseDedupForScanAsync(request, resolved, ct);
            if (conflict is not null)
            {
                return BuildInvalidScan(resolved, "barcode_used_in_other_doc", conflict);
            }
        }

        // 7. 若传入已有单据上下文，触发通用单据内核 ScanAsync 门禁校验
        long? matchedLineId = null;
        IReadOnlyList<string> warnings = [];
        if (isItemOrBarcodeScan
            && !string.IsNullOrWhiteSpace(effectiveDocType)
            && effectiveDocId is > 0
            && docTypeRegistry.TryGet(effectiveDocType, out var def))
        {
            try
            {
                var docScanRes = await documentCommands.ScanAsync(new DocumentScanRequest
                {
                    DocType = def.Code,
                    ScanValue = raw,
                    DocumentId = effectiveDocId,
                    LineId = request.LineId
                }, ct);
                matchedLineId = docScanRes.MatchedLineId;
                warnings = docScanRes.Warnings;
            }
            catch (BizException ex)
            {
                return BuildInvalidScan(resolved, "gate_rejected", ex.Message);
            }
        }

        return new PdaScanCheckResultDto
        {
            Valid = true,
            Matched = resolved.Matched,
            RawValue = resolved.RawValue,
            Kind = resolved.Kind,
            Barcode = resolved.Barcode,
            Container = resolved.Container,
            ExpandedBarcodes = resolved.ExpandedBarcodes,
            Material = resolved.Material,
            Warehouse = resolved.Warehouse,
            Location = resolved.Location,
            Document = resolved.Document,
            MatchedLineId = matchedLineId,
            Warnings = warnings
        };
    }

    public async Task<PagedResult<PdaTodoDocDto>> GetTodosAsync(
        string docType,
        string? keyword = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        var def = docTypeRegistry.GetRequired(docType);
        await EnsureAnyDocumentPermissionAsync(def.Code, [PermissionActions.Select, PermissionActions.Create, PermissionActions.Update, PermissionActions.Other], ct);

        page = page < 1 ? 1 : page;
        pageSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var tenantId = ResolveTenantId();
        var items = new List<PdaTodoDocDto>();
        var seenDocKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. 本单据待作业列表（两步法已审核待执行，以及审核即过账单据的草稿/已确认待审核单）
        var includeDrafts = string.Equals(def.Code, "pur_receive", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "pur_iqc", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "pur_receipt", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "pur_temp_receipt", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "pur_return", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "sal_delivery", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "sal_return", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "oth_in", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "oth_out", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "inv_scrap", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "inv_move", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(def.Code, "stk_adjust", StringComparison.OrdinalIgnoreCase);

        var ownDocs = await LoadOwnTodoDocumentsAsync(def, tenantId, includeDrafts, ct);
        foreach (var dto in ownDocs)
        {
            if (seenDocKeys.Add($"{dto.TodoKind}:{dto.DocType}:{dto.Id}"))
            {
                items.Add(dto);
            }
        }

        // 2. 上游流转可拉单来源候选（复用 LowCode ITransitionExecutionService；stk_diff 待办仅返回本单未审核差异单）
        if (transitionExecutionService is not null
            && !string.Equals(def.Code, StocktakeDocTypes.Diff, StringComparison.OrdinalIgnoreCase)
            && await HasPermissionAsync($"lc:{def.Code}:{PermissionActions.Create}", ct))
        {
            try
            {
                var pullResp = await transitionExecutionService.GetPullCandidatesAsync(
                    def.Code,
                    new PullCandidatesRequest { Keyword = keyword, Page = 1, PageSize = 100 },
                    ct);

                var groupedPulls = await BuildPullCandidateTodosAsync(pullResp.Items, ct);
                var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
                foreach (var dto in groupedPulls)
                {
                    if (hasWhScope && (allowedWhIds.Count == 0 || (dto.WarehouseId is > 0 && !allowedWhIds.Contains(dto.WarehouseId.Value))))
                    {
                        continue;
                    }
                    if (seenDocKeys.Add($"{dto.TodoKind}:{dto.SourcePage}:{dto.Id}"))
                    {
                        items.Add(dto);
                    }
                }
            }
            catch (BizException)
            {
                // 页面未发布或无流转规则时忽略拉单候选，保留本单据待办
            }
        }

        var kw = keyword?.Trim();
        if (!string.IsNullOrEmpty(kw))
        {
            items = items.Where(x =>
                    x.DocNo.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(x.SourceDocNo) && x.SourceDocNo.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(x.PartnerName) && x.PartnerName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(x.WarehouseName) && x.WarehouseName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    || x.Lines.Any(l =>
                        l.MaterialCode.Contains(kw, StringComparison.OrdinalIgnoreCase)
                        || l.MaterialName.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var total = items.Count;
        var paged = items
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new PagedResult<PdaTodoDocDto>
        {
            Items = paged,
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<PdaDocumentDetailDto> GetDocumentDetailAsync(
        string docType,
        long id,
        CancellationToken ct = default)
    {
        var def = docTypeRegistry.GetRequired(docType);
        await EnsurePermissionAsync($"lc:{def.Code}:{PermissionActions.Select}", ct);

        var doc = await documentCommands.GetByIdAsync(def.Code, id, ct)
            ?? throw new BizException("单据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (TryGetRestrictedWarehouses(out var allowedWhIds))
        {
            var hasAccess = allowedWhIds.Count > 0 && (
                (doc.WarehouseId is > 0 && allowedWhIds.Contains(doc.WarehouseId.Value))
                || (doc.ToWarehouseId is > 0 && allowedWhIds.Contains(doc.ToWarehouseId.Value))
                || doc.Lines.Any(l => (l.WarehouseId is > 0 && allowedWhIds.Contains(l.WarehouseId.Value))
                                      || (l.ToWarehouseId is > 0 && allowedWhIds.Contains(l.ToWarehouseId.Value))));
            if (!hasAccess && (doc.WarehouseId is > 0 || doc.ToWarehouseId is > 0 || doc.Lines.Any(l => l.WarehouseId is > 0 || l.ToWarehouseId is > 0)))
            {
                throw new BizException("当前用户无权查看所选仓库的单据", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }
        }

        var matIds = doc.Lines.Select(l => l.MaterialId).Where(x => x > 0).Distinct().ToList();
        var uomIds = doc.Lines.Where(l => l.UomId is > 0).Select(l => l.UomId!.Value).Distinct().ToList();
        var whIds = new[] { doc.WarehouseId, doc.ToWarehouseId }
            .Concat(doc.Lines.Select(l => l.WarehouseId))
            .Concat(doc.Lines.Select(l => l.ToWarehouseId))
            .Where(x => x is > 0)
            .Select(x => x!.Value)
            .Distinct()
            .ToList();
        var locIds = doc.Lines.Select(l => l.LocationId)
            .Concat(doc.Lines.Select(l => l.ToLocationId))
            .Where(x => x is > 0)
            .Select(x => x!.Value)
            .Distinct()
            .ToList();
        var partnerIds = doc.PartnerId is > 0 ? new List<long> { doc.PartnerId.Value } : [];

        var matMap = matIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        // 补足物料默认库存单位名称
        foreach (var m in matMap.Values)
        {
            if (m.StockUomId > 0 && !uomIds.Contains(m.StockUomId))
            {
                uomIds.Add(m.StockUomId);
            }
        }

        var uomMap = uomIds.Count == 0
            ? []
            : (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).ToListAsync(ct))
                .ToDictionary(u => u.Id);
        var whMap = whIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);
        var locMap = locIds.Count == 0
            ? []
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);
        var partnerMap = partnerIds.Count == 0
            ? []
            : (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id)).ToListAsync(ct))
                .ToDictionary(p => p.Id);

        if (string.Equals(def.Code, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase))
        {
            doc.ExtraFields.TryAdd("inspect_plan_code", null);
            doc.ExtraFields.TryAdd("sampling_mode", null);
            doc.ExtraFields.TryAdd("sample_qty", null);
            doc.ExtraFields.TryAdd("aql_code_letter", null);
            doc.ExtraFields.TryAdd("aql_ac", null);
            doc.ExtraFields.TryAdd("aql_re", null);
            doc.ExtraFields.TryAdd("aql_severity", null);
            doc.ExtraFields.TryAdd("conclusion", PurchaseIqcConclusions.Pending);
            doc.ExtraFields.TryAdd("defect_desc", null);
        }

        var detailTenantId = doc.TenantId > 0 ? doc.TenantId : ResolveTenantId();
        var usePurchaseRealRemaining = string.Equals(def.Code, PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase)
            || string.Equals(def.Code, PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase)
            || string.Equals(def.Code, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
            || (string.Equals(def.Code, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase) && doc.DocStatus == DocStatuses.Audited);

        var realRemainingMap = usePurchaseRealRemaining
            ? await ComputePurchaseLineRemainingMapAsync(def.Code, doc.Lines.Select(l => l.Id).ToList(), detailTenantId, ct)
            : [];

        var lineDetails = doc.Lines.Select(l =>
        {
            matMap.TryGetValue(l.MaterialId, out var mat);
            var effUomId = l.UomId ?? mat?.StockUomId;
            MdUom? uom = null;
            if (effUomId.HasValue)
            {
                uomMap.TryGetValue(effUomId.Value, out uom);
            }

            var effWhId = l.WarehouseId ?? doc.WarehouseId;
            MdWarehouse? wh = null;
            if (effWhId.HasValue)
            {
                whMap.TryGetValue(effWhId.Value, out wh);
            }

            MdLocation? loc = null;
            if (l.LocationId.HasValue)
            {
                locMap.TryGetValue(l.LocationId.Value, out loc);
            }

            var effToWhId = l.ToWarehouseId ?? doc.ToWarehouseId;
            MdWarehouse? toWh = null;
            if (effToWhId.HasValue)
            {
                whMap.TryGetValue(effToWhId.Value, out toWh);
            }

            MdLocation? toLoc = null;
            if (l.ToLocationId.HasValue)
            {
                locMap.TryGetValue(l.ToLocationId.Value, out toLoc);
            }

            if (string.Equals(def.Code, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase))
            {
                l.ExtraFields.TryAdd("inspect_qty", 0m);
                l.ExtraFields["qualified_qty"] = l.QualifiedQty;
                l.ExtraFields["unqualified_qty"] = l.UnqualifiedQty;
                l.ExtraFields.TryAdd("defect_desc", null);
            }

            return new PdaDocumentLineDetailDto
            {
                Line = l,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                ControlType = mat?.ControlType,
                InspectMode = mat?.InspectMode,
                RemainingQty = realRemainingMap.TryGetValue(l.Id, out var realRem)
                    ? realRem
                    : Math.Max(0m, l.Qty - l.ExecutedQty),
                UomCode = uom?.Code,
                UomName = uom?.Name,
                WarehouseCode = wh?.Code,
                WarehouseName = wh?.Name,
                LocationCode = loc?.Code,
                LocationName = loc?.Name,
                ToWarehouseCode = toWh?.Code,
                ToWarehouseName = toWh?.Name,
                ToLocationCode = toLoc?.Code,
                ToLocationName = toLoc?.Name
            };
        }).ToList();

        return new PdaDocumentDetailDto
        {
            Document = doc,
            DocTypeName = def.Name,
            PartnerName = doc.PartnerId.HasValue && partnerMap.TryGetValue(doc.PartnerId.Value, out var p) ? p.Name : null,
            WarehouseName = doc.WarehouseId.HasValue && whMap.TryGetValue(doc.WarehouseId.Value, out var w) ? w.Name : null,
            ToWarehouseName = doc.ToWarehouseId.HasValue && whMap.TryGetValue(doc.ToWarehouseId.Value, out var tw) ? tw.Name : null,
            Lines = lineDetails
        };
    }

    public async Task<PdaCommandResponseDto<DocumentCommandResult>> SubmitDocumentAsync(
        string docType,
        PdaDocumentSubmitRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var def = docTypeRegistry.GetRequired(docType);
        var requiredPerm = request.Id is > 0
            ? $"lc:{def.Code}:{PermissionActions.Update}"
            : $"lc:{def.Code}:{PermissionActions.Create}";
        await EnsurePermissionAsync(requiredPerm, ct);

        return await idempotencyService.ExecuteIdempotentAsync(
            def.Code,
            "pda:submit",
            idempotencyKey,
            request.BizDedupKey,
            async () =>
            {
                var doc = BuildAggregateFromSubmitRequest(def.Code, request);

                var isScrap = string.Equals(def.Code, OtherScrapDocTypes.Scrap, StringComparison.OrdinalIgnoreCase);
                var scrapRequireApproval = false;
                if (isScrap)
                {
                    NormalizeScrapDocumentFields(doc);
                    var effectiveWhId = request.WarehouseId is > 0
                        ? request.WarehouseId
                        : doc.Lines.Select(l => l.WarehouseId).FirstOrDefault(w => w is > 0);
                    scrapRequireApproval = await ReadParamWithFallbackAsync(
                        InventoryParamKeys.ScrapPdaRequireApproval,
                        new ParamResolveContext(WarehouseId: effectiveWhId),
                        false,
                        ct);
                    if (scrapRequireApproval)
                    {
                        doc.AutoAudit = false;
                    }
                }

                var generatedTrackings = await PrepareAndValidateUnitBarcodesForSubmitAsync(def, doc, request, ct);

                await bizDedupService.ValidateBeforeSubmitAsync(def.Code, doc, ct);

                var res = await documentCommands.SaveAsync(new DocumentSaveRequest
                {
                    DocType = def.Code,
                    Document = doc,
                    ExpectedVersion = request.ExpectedVersion,
                    IdempotencyKey = null,
                    BizDedupKey = null
                }, ct);

                await EnsureSourceDocLinksForPdaDocumentAsync(def.Code, res.Document, ct);

                if (request.SubmitAndExecute && !res.AutoAudited && !scrapRequireApproval)
                {
                    if (res.Document.DocStatus == DocStatuses.Draft
                        && res.Document.CanTransition(def.States, DocAction.Confirm))
                    {
                        res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                        {
                            DocType = def.Code,
                            DocumentId = res.Document.Id,
                            Action = DocAction.Confirm,
                            ExpectedVersion = res.Document.Version
                        }, ct);
                    }

                    if (res.Document.DocStatus == DocStatuses.Confirmed
                        && res.Document.CanTransition(def.States, DocAction.Audit))
                    {
                        res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                        {
                            DocType = def.Code,
                            DocumentId = res.Document.Id,
                            Action = DocAction.Audit,
                            ExpectedVersion = res.Document.Version
                        }, ct);
                    }

                    if (res.Document.Progress != DocProgresses.Completed
                        && res.Document.CanTransition(def.States, DocAction.Execute)
                        && def.Execution.TryGetValue(DocAction.Execute, out var execSpec)
                        && execSpec.SupportsAutoAudit)
                    {
                        res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                        {
                            DocType = def.Code,
                            DocumentId = res.Document.Id,
                            Action = DocAction.Execute,
                            ExpectedVersion = res.Document.Version
                        }, ct);
                    }
                }

                IReadOnlyList<BcBarcodeDto> generatedDtos = [];
                if (generatedTrackings.Count > 0)
                {
                    await FinalizeGeneratedUnitBarcodeTraceabilityAsync(def, res.Document, generatedTrackings, ct);
                    generatedDtos = await LoadGeneratedBarcodeDtosAsync(
                        generatedTrackings.Select(t => t.BarcodeId).ToList(),
                        ct);
                }

                var message = scrapRequireApproval
                    ? $"报废单「{res.Document.DocNo}」已生成草稿待审核（未扣减库存）"
                    : null;

                if (string.Equals(def.Code, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase))
                {
                    await AttachGeneratedIqcAsync(res, ct);
                }

                return (res, (IReadOnlyList<BcBarcodeDto>?)generatedDtos, message);
            },
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<DocumentCommandResult>> ExecuteDocumentActionAsync(
        string docType,
        long id,
        string actionCode,
        PdaDocumentActionRequest? request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        var def = docTypeRegistry.GetRequired(docType);
        var docAction = ParseDocAction(actionCode);
        var permSuffix = MapActionToPermission(def, docAction);
        // 调入确认在状态机里是 execute。PDA 与后台都走这个动作；
        // 仓管角色可能只有「调入确认」按钮权限，没有「其他操作」。
        if (string.Equals(def.Code, "inv_transfer", StringComparison.OrdinalIgnoreCase)
            && docAction == DocAction.Execute)
        {
            await EnsureAnyPermissionsAsync(
                [$"lc:{def.Code}:{PermissionActions.Other}", "lc:inv_transfer:action:confirm_in"],
                ct);
        }
        else
        {
            await EnsurePermissionAsync($"lc:{def.Code}:{permSuffix}", ct);
        }

        var body = request ?? new PdaDocumentActionRequest();

        return await idempotencyService.ExecuteIdempotentAsync(
            def.Code,
            $"pda:action:{docAction.ToString().ToLowerInvariant()}",
            idempotencyKey,
            body.BizDedupKey,
            async () =>
            {
                DocumentAggregate? currentDoc = null;
                if (docAction is DocAction.Confirm or DocAction.Audit or DocAction.Execute)
                {
                    currentDoc = await documentCommands.GetByIdAsync(def.Code, id, ct);
                    if (currentDoc is not null)
                    {
                        await EnsureUnitBarcodesBoundForInboundDocumentAsync(def, currentDoc, ct);
                        await bizDedupService.ValidateBeforeSubmitAsync(def.Code, currentDoc, ct);
                    }
                }

                Dictionary<string, object?>? unwrappedPayload = null;
                if (body.Payload is not null)
                {
                    unwrappedPayload = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in body.Payload)
                    {
                        unwrappedPayload[k] = UnwrapJsonValue(v);
                    }
                }

                var effectiveExpectedVersion = body.ExpectedVersion;
                if (docAction == DocAction.Audit
                    && currentDoc is { DocStatus: DocStatuses.Draft }
                    && currentDoc.CanTransition(def.States, DocAction.Confirm))
                {
                    var confirmRes = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = def.Code,
                        DocumentId = id,
                        Action = DocAction.Confirm,
                        ExpectedVersion = effectiveExpectedVersion
                    }, ct);
                    effectiveExpectedVersion = confirmRes.Document.Version;
                }

                return await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                {
                    DocType = def.Code,
                    DocumentId = id,
                    Action = docAction,
                    IdempotencyKey = null,
                    BizDedupKey = null,
                    ExpectedVersion = effectiveExpectedVersion,
                    Opinion = body.Opinion,
                    Reason = body.Reason,
                    LineId = body.LineId,
                    Qty = body.Qty,
                    AllowedStocktakeId = body.AllowedStocktakeId,
                    AllowFifoOverride = body.AllowFifoOverride,
                    OverrideReason = body.OverrideReason,
                    AuthorizedByUserId = body.AuthorizedByUserId,
                    Payload = unwrappedPayload
                }, ct);
            },
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<DocumentCommandResult>> InspectIqcAsync(
        long id,
        PdaIqcInspectRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync($"lc:{PurchaseDocTypes.Iqc}:{PermissionActions.Update}", ct);
        await EnsurePermissionAsync($"lc:{PurchaseDocTypes.Iqc}:{PermissionActions.Audit}", ct);

        return await idempotencyService.ExecuteIdempotentAsync(
            PurchaseDocTypes.Iqc,
            "pda:iqc:inspect",
            idempotencyKey,
            null,
            async () =>
            {
                var def = docTypeRegistry.GetRequired(PurchaseDocTypes.Iqc);
                var doc = await documentCommands.GetByIdAsync(def.Code, id, ct)
                    ?? throw new BizException("来料检验单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

                EnsureDocumentWarehouseAccess(doc);

                if (doc.DocStatus is DocStatuses.Audited or DocStatuses.Closed)
                {
                    throw new BizException($"来料检验单「{doc.DocNo}」已审核，不能重复提交检验结果", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }

                if (request.ExpectedVersion.HasValue && doc.Version != request.ExpectedVersion.Value)
                {
                    throw new BizException("单据已被他人修改，请刷新后重试", StatusCodes.Status409Conflict, StatusCodes.Status409Conflict);
                }

                var reqLines = request.Lines ?? [];
                if (reqLines.Count == 0)
                {
                    throw new BizException("请至少提交一条来料检验明细结果", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }

                var lineMap = doc.Lines.ToDictionary(l => l.Id);
                var seenLineIds = new HashSet<long>();
                for (var i = 0; i < reqLines.Count; i++)
                {
                    var reqLine = reqLines[i];
                    if (!seenLineIds.Add(reqLine.LineId))
                    {
                        throw new BizException($"检验明细行 {reqLine.LineId} 不能重复提交", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }

                    if (!lineMap.TryGetValue(reqLine.LineId, out var target))
                    {
                        throw new BizException($"来料检验明细行 {reqLine.LineId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
                    }

                    if (reqLine.QualifiedQty < 0m || reqLine.UnqualifiedQty < 0m)
                    {
                        throw new BizException($"第 {i + 1} 行合格数量与不合格数量不能为负数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }

                    var lineInspectQty = reqLine.QualifiedQty + reqLine.UnqualifiedQty;
                    if (lineInspectQty <= 0m)
                    {
                        throw new BizException($"第 {i + 1} 行合格数量与不合格数量之和必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }

                    if (lineInspectQty > target.Qty)
                    {
                        throw new BizException($"第 {i + 1} 行合格数量与不合格数量之和不能超过待检数量 {target.Qty:0.######}", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }

                    target.QualifiedQty = reqLine.QualifiedQty;
                    target.UnqualifiedQty = reqLine.UnqualifiedQty;
                    target.ExtraFields["inspect_qty"] = lineInspectQty;
                    target.ExtraFields["conclusion"] = ResolveIqcConclusion(reqLine.QualifiedQty, reqLine.UnqualifiedQty);
                    if (reqLine.DefectDesc is not null)
                    {
                        target.ExtraFields["defect_desc"] = string.IsNullOrWhiteSpace(reqLine.DefectDesc)
                            ? null
                            : reqLine.DefectDesc.Trim();
                    }
                }

                var totalQual = doc.Lines.Sum(l => l.QualifiedQty);
                var totalUnqual = doc.Lines.Sum(l => l.UnqualifiedQty);
                var derivedConclusion = ResolveIqcConclusion(totalQual, totalUnqual);

                string finalConclusion;
                if (!string.IsNullOrWhiteSpace(request.Conclusion))
                {
                    finalConclusion = request.Conclusion.Trim().ToLowerInvariant();
                    if (finalConclusion is not (PurchaseIqcConclusions.Qualified or PurchaseIqcConclusions.PartialQualified or PurchaseIqcConclusions.Unqualified))
                    {
                        throw new BizException("检验结论必须为 qualified、partial_qualified 或 unqualified", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }

                    if (!string.Equals(derivedConclusion, PurchaseIqcConclusions.Pending, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(finalConclusion, derivedConclusion, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new BizException($"表头检验结论 '{finalConclusion}' 与明细数量推导结论 '{derivedConclusion}' 不一致", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }
                }
                else
                {
                    finalConclusion = derivedConclusion;
                }

                doc.ExtraFields["conclusion"] = finalConclusion;
                if (request.DefectDesc is not null)
                {
                    doc.ExtraFields["defect_desc"] = string.IsNullOrWhiteSpace(request.DefectDesc)
                        ? null
                        : request.DefectDesc.Trim();
                }

                if (!string.IsNullOrWhiteSpace(request.Remark))
                {
                    doc.Remark = request.Remark.Trim();
                }

                if (doc.DocStatus == DocStatuses.Confirmed && doc.CanTransition(def.States, DocAction.Unconfirm))
                {
                    var unconfirmRes = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = def.Code,
                        DocumentId = id,
                        Action = DocAction.Unconfirm,
                        ExpectedVersion = doc.Version
                    }, ct);
                    doc.DocStatus = unconfirmRes.Document.DocStatus;
                    doc.Version = unconfirmRes.Document.Version;
                }

                var res = await documentCommands.SaveAsync(new DocumentSaveRequest
                {
                    DocType = def.Code,
                    Document = doc,
                    ExpectedVersion = doc.Version
                }, ct);

                if (res.Document.DocStatus == DocStatuses.Draft && res.Document.CanTransition(def.States, DocAction.Confirm))
                {
                    res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = def.Code,
                        DocumentId = id,
                        Action = DocAction.Confirm,
                        ExpectedVersion = res.Document.Version
                    }, ct);
                }

                if (res.Document.DocStatus == DocStatuses.Confirmed && res.Document.CanTransition(def.States, DocAction.Audit))
                {
                    res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = def.Code,
                        DocumentId = id,
                        Action = DocAction.Audit,
                        ExpectedVersion = res.Document.Version
                    }, ct);
                }

                return res;
            },
            response,
            ct);
    }

    private void EnsureDocumentWarehouseAccess(DocumentAggregate doc)
    {
        if (!TryGetRestrictedWarehouses(out var allowedWhIds))
        {
            return;
        }

        var hasWarehouseRef = doc.WarehouseId is > 0
            || doc.ToWarehouseId is > 0
            || doc.Lines.Any(l => l.WarehouseId is > 0 || l.ToWarehouseId is > 0);
        if (!hasWarehouseRef)
        {
            return;
        }

        var hasAccess = allowedWhIds.Count > 0 && (
            (doc.WarehouseId is > 0 && allowedWhIds.Contains(doc.WarehouseId.Value))
            || (doc.ToWarehouseId is > 0 && allowedWhIds.Contains(doc.ToWarehouseId.Value))
            || doc.Lines.Any(l => (l.WarehouseId is > 0 && allowedWhIds.Contains(l.WarehouseId.Value))
                                  || (l.ToWarehouseId is > 0 && allowedWhIds.Contains(l.ToWarehouseId.Value))));
        if (!hasAccess)
        {
            throw new BizException("当前用户无权操作所选仓库的单据", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private static string ResolveIqcConclusion(decimal qualifiedQty, decimal unqualifiedQty)
    {
        if (qualifiedQty > 0m && unqualifiedQty <= 0m) return PurchaseIqcConclusions.Qualified;
        if (unqualifiedQty > 0m && qualifiedQty <= 0m) return PurchaseIqcConclusions.Unqualified;
        if (qualifiedQty > 0m && unqualifiedQty > 0m) return PurchaseIqcConclusions.PartialQualified;
        return PurchaseIqcConclusions.Pending;
    }

    public async Task<PdaCommandResponseDto<DocumentCommandResult>> SubmitStocktakeCountAsync(
        long planId,
        PdaStocktakeCountRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync($"lc:{StocktakeDocTypes.Plan}:{PermissionActions.Update}", ct);

        return await idempotencyService.ExecuteIdempotentAsync(
            StocktakeDocTypes.Plan,
            "pda:stocktake:count",
            idempotencyKey,
            null,
            async () =>
            {
                var doc = await documentCommands.GetByIdAsync(StocktakeDocTypes.Plan, planId, ct)
                    ?? throw new BizException("盘点计划单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

                var headerDiffReason = string.IsNullOrWhiteSpace(request.DiffReason) ? null : request.DiffReason.Trim();

                if (request.Lines is { Count: > 0 })
                {
                    var lineMap = doc.Lines.ToDictionary(l => l.Id);
                    foreach (var reqLine in request.Lines)
                    {
                        if (!lineMap.TryGetValue(reqLine.LineId, out var target))
                        {
                            throw new BizException($"盘点明细行 {reqLine.LineId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
                        }

                        if (reqLine.FirstCountQty.HasValue)
                        {
                            target.ExtraFields["first_count_qty"] = reqLine.FirstCountQty.Value;
                        }

                        if (reqLine.RecountQty.HasValue)
                        {
                            target.ExtraFields["recount_qty"] = reqLine.RecountQty.Value;
                        }

                        var lineDiffReason = !string.IsNullOrWhiteSpace(reqLine.DiffReason)
                            ? reqLine.DiffReason.Trim()
                            : headerDiffReason;
                        if (!string.IsNullOrWhiteSpace(lineDiffReason))
                        {
                            target.ExtraFields["diff_reason"] = lineDiffReason;
                            target.Remark = lineDiffReason;
                        }
                        else if (!string.IsNullOrWhiteSpace(reqLine.Remark))
                        {
                            target.Remark = reqLine.Remark.Trim();
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(request.Remark))
                {
                    doc.Remark = request.Remark.Trim();
                }

                var res = await documentCommands.SaveAsync(new DocumentSaveRequest
                {
                    DocType = StocktakeDocTypes.Plan,
                    Document = doc,
                    ExpectedVersion = request.ExpectedVersion ?? doc.Version
                }, ct);

                long? diffDocId = null;
                string? diffDocNo = null;
                if (request.Submit)
                {
                    res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = StocktakeDocTypes.Plan,
                        DocumentId = planId,
                        Action = DocAction.Execute,
                        ExpectedVersion = res.Document.Version,
                        Opinion = request.Remark ?? headerDiffReason,
                        Reason = request.Remark ?? headerDiffReason
                    }, ct);

                    var tenantId = res.Document.TenantId > 0 ? res.Document.TenantId : ResolveTenantId();
                    var planHdr = await db.Queryable<WmsStkPlanHeader>()
                        .Where(h => h.Id == planId && h.TenantId == tenantId && !h.IsDeleted)
                        .Select(h => new { h.DiffDocId })
                        .FirstAsync(ct);

                    if (planHdr?.DiffDocId is > 0)
                    {
                        var diffHdr = await db.Queryable<WmsStkDiffHeader>()
                            .Where(d => d.Id == planHdr.DiffDocId.Value && d.TenantId == tenantId && !d.IsDeleted)
                            .Select(d => new { d.Id, d.DocNo })
                            .FirstAsync(ct);

                        diffDocId = diffHdr?.Id ?? planHdr.DiffDocId.Value;
                        diffDocNo = diffHdr?.DocNo;
                        res.Document.ExtraFields["diff_doc_id"] = diffDocId;
                        if (!string.IsNullOrWhiteSpace(diffDocNo))
                        {
                            res.Document.ExtraFields["diff_doc_no"] = diffDocNo;
                        }
                    }
                }

                return new DocumentCommandResult
                {
                    Document = res.Document,
                    Duplicated = res.Duplicated,
                    AutoAudited = res.AutoAudited,
                    PostingId = res.PostingId,
                    ReversedPostingId = res.ReversedPostingId,
                    Warnings = res.Warnings,
                    Data = new PdaStocktakeCountResultDto
                    {
                        DiffDocId = diffDocId,
                        DiffDocNo = diffDocNo
                    }
                };
            },
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<DocumentCommandResult>> AuditStocktakeDiffAsync(
        long diffId,
        PdaAuditStocktakeDiffRequest? request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{StocktakeDocTypes.Diff}:{PermissionActions.Audit}", ct);
        var body = request ?? new PdaAuditStocktakeDiffRequest();

        return await idempotencyService.ExecuteIdempotentAsync(
            StocktakeDocTypes.Diff,
            "pda:stocktake:diff:audit",
            idempotencyKey,
            null,
            async () =>
            {
                var def = docTypeRegistry.GetRequired(StocktakeDocTypes.Diff);
                var doc = await documentCommands.GetByIdAsync(def.Code, diffId, ct)
                    ?? throw new BizException("盘点差异单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

                EnsureDocumentWarehouseAccess(doc);

                if (doc.DocStatus is DocStatuses.Audited or DocStatuses.Closed)
                {
                    throw new BizException($"盘点差异单「{doc.DocNo}」已审核，不能重复审核", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }

                if (body.ExpectedVersion.HasValue && doc.Version != body.ExpectedVersion.Value)
                {
                    throw new BizException("单据已被他人修改，请刷新后重试", StatusCodes.Status409Conflict, StatusCodes.Status409Conflict);
                }

                var headerReason = string.IsNullOrWhiteSpace(body.DiffReason) ? null : body.DiffReason.Trim();
                var anyLineModified = false;

                if (body.Lines is { Count: > 0 })
                {
                    var lineMap = doc.Lines.ToDictionary(l => l.Id);
                    foreach (var reqLine in body.Lines)
                    {
                        if (!lineMap.TryGetValue(reqLine.LineId, out var target))
                        {
                            throw new BizException($"盘点差异明细行 {reqLine.LineId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
                        }

                        if (!string.IsNullOrWhiteSpace(reqLine.DiffReason))
                        {
                            var reason = reqLine.DiffReason.Trim();
                            target.ExtraFields["diff_reason"] = reason;
                            if (string.IsNullOrWhiteSpace(target.Remark))
                            {
                                target.Remark = reason;
                            }
                            anyLineModified = true;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(headerReason))
                {
                    foreach (var line in doc.Lines)
                    {
                        var existingReason = ReadExtraString(line.ExtraFields, "diff_reason");
                        if (string.IsNullOrWhiteSpace(existingReason) || existingReason.Length < 4)
                        {
                            line.ExtraFields["diff_reason"] = headerReason;
                            if (string.IsNullOrWhiteSpace(line.Remark))
                            {
                                line.Remark = headerReason;
                            }
                            anyLineModified = true;
                        }
                    }
                }

                DocumentCommandResult? latestRes = null;
                if (anyLineModified)
                {
                    if (doc.DocStatus == DocStatuses.Confirmed && doc.CanTransition(def.States, DocAction.Unconfirm))
                    {
                        var unconfirmRes = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                        {
                            DocType = def.Code,
                            DocumentId = diffId,
                            Action = DocAction.Unconfirm,
                            ExpectedVersion = doc.Version
                        }, ct);
                        doc.DocStatus = unconfirmRes.Document.DocStatus;
                        doc.Version = unconfirmRes.Document.Version;
                    }

                    latestRes = await documentCommands.SaveAsync(new DocumentSaveRequest
                    {
                        DocType = def.Code,
                        Document = doc,
                        ExpectedVersion = doc.Version
                    }, ct);
                    doc = latestRes.Document;
                }

                if (doc.DocStatus == DocStatuses.Draft && doc.CanTransition(def.States, DocAction.Confirm))
                {
                    latestRes = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = def.Code,
                        DocumentId = diffId,
                        Action = DocAction.Confirm,
                        ExpectedVersion = doc.Version
                    }, ct);
                    doc = latestRes.Document;
                }

                if (doc.DocStatus == DocStatuses.Confirmed && doc.CanTransition(def.States, DocAction.Audit))
                {
                    latestRes = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                    {
                        DocType = def.Code,
                        DocumentId = diffId,
                        Action = DocAction.Audit,
                        ExpectedVersion = doc.Version,
                        Opinion = headerReason,
                        Reason = headerReason
                    }, ct);
                }

                return latestRes ?? new DocumentCommandResult { Document = doc };
            },
            response,
            ct);
    }

    // ==================== 条码与容器现场写入（强幂等委托） ====================

    public Task<PdaCommandResponseDto<BarcodeGenerateResultDto>> GenerateBarcodesAsync(
        BarcodeGenerateRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_barcode",
            "pda:barcode:generate",
            idempotencyKey,
            request.BizDedupKey,
            () =>
            {
                request.IdempotencyKey = null;
                request.BizDedupKey = null;
                return barcodeGeneration.GenerateOrPreviewAsync(request, ct);
            },
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<BarcodeGenerateResultDto>> BindInStockBarcodesAsync(
        PdaBindInStockBarcodeRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync("barcode:barcode:create", ct);

        if (TryGetRestrictedWarehouses(out var allowedWhIds)
            && (allowedWhIds.Count == 0 || !allowedWhIds.Contains(request.WarehouseId)))
        {
            throw new BizException("当前用户无权操作所选仓库", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }

        return await idempotencyService.ExecuteIdempotentAsync(
            "pda_barcode",
            "pda:barcode:bind-in-stock",
            idempotencyKey,
            null,
            async () =>
            {
                var result = await barcodeGeneration.BindInStockAsync(new BarcodeBindInStockRequest
                {
                    MaterialId = request.MaterialId,
                    WarehouseId = request.WarehouseId,
                    LocationId = request.LocationId,
                    LotNo = request.LotNo,
                    Kind = request.Kind,
                    TotalQty = request.TotalQty,
                    PerPackQty = request.PerPackQty,
                    ProduceDate = request.ProduceDate,
                    Remark = request.Remark
                }, ct);

                return (result, result.Barcodes, (string?)null);
            },
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<BarcodeOperationResultDto>> ReprintBarcodeAsync(
        string code,
        BarcodeReprintRequest? request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        var req = request ?? new BarcodeReprintRequest();
        var unescapedCode = Uri.UnescapeDataString(code).Trim();
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_barcode",
            "pda:barcode:reprint",
            idempotencyKey,
            req.BizDedupKey,
            async () =>
            {
                req.IdempotencyKey = null;
                req.BizDedupKey = null;
                if (string.IsNullOrWhiteSpace(req.Terminal))
                {
                    req.Terminal = PrintTerminals.Pda;
                }

                if (string.IsNullOrWhiteSpace(req.TemplateCode) && !string.IsNullOrEmpty(unescapedCode))
                {
                    var kind = await db.Queryable<BcBarcode>()
                        .Where(b => b.Code == unescapedCode && !b.IsDeleted)
                        .Select(b => b.Kind)
                        .FirstAsync(ct);

                    req.TemplateCode = BarcodeKinds.Normalize(kind) switch
                    {
                        BarcodeKinds.Lot => "bc_lot_label",
                        BarcodeKinds.Container => "bc_container_label",
                        _ => "bc_unit_label"
                    };
                }

                return await barcodeOperation.ReprintAsync(unescapedCode, req, ct);
            },
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<BarcodeOperationResultDto>> SplitBarcodeAsync(
        string code,
        BarcodeSplitRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_barcode",
            "pda:barcode:split",
            idempotencyKey,
            request.BizDedupKey,
            () =>
            {
                request.IdempotencyKey = null;
                request.BizDedupKey = null;
                return barcodeOperation.SplitAsync(Uri.UnescapeDataString(code), request, ct);
            },
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<BarcodeOperationResultDto>> MergeBarcodesAsync(
        string code,
        BarcodeMergeRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_barcode",
            "pda:barcode:merge",
            idempotencyKey,
            request.BizDedupKey,
            () =>
            {
                request.IdempotencyKey = null;
                request.BizDedupKey = null;
                return barcodeOperation.MergeAsync(Uri.UnescapeDataString(code), request, ct);
            },
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<ContainerDetailDto>> PackContainerAsync(
        string code,
        ContainerPackRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_container",
            "pda:container:pack",
            idempotencyKey,
            null,
            () =>
            {
                request.IdempotencyKey = null;
                return containerService.PackAsync(Uri.UnescapeDataString(code), request, ct);
            },
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<ContainerDetailDto>> UnpackContainerAsync(
        string code,
        ContainerUnpackRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_container",
            "pda:container:unpack",
            idempotencyKey,
            null,
            () =>
            {
                request.IdempotencyKey = null;
                return containerService.UnpackAsync(Uri.UnescapeDataString(code), request, ct);
            },
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<ContainerTransferResultDto>> TransferContainerAsync(
        string code,
        ContainerTransferRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return idempotencyService.ExecuteIdempotentAsync(
            "pda_container",
            "pda:container:transfer",
            idempotencyKey,
            null,
            () =>
            {
                request.IdempotencyKey = null;
                return containerService.TransferAsync(Uri.UnescapeDataString(code), request, ct);
            },
            response,
            ct);
    }

    // ==================== 只读查询 & Lookup ====================

    public Task<PagedResult<InvBalanceDto>> GetInventoryBalancesAsync(
        InventoryBalancePageQuery query,
        CancellationToken ct = default)
        => inventoryQuery.GetBalancesAsync(query, ct);

    public async Task<List<PdaAvailableLotDto>> GetAvailableLotsAsync(
        long materialId,
        long? warehouseId = null,
        string? keyword = null,
        string? sourceDocType = null,
        long? sourceDocId = null,
        CancellationToken ct = default)
    {
        await EnsureAnyPermissionsAsync(
            ["inv:balance:select", "lc:sal_delivery:select", "lc:sal_delivery:create", "lc:sal_delivery:update", "mes:issue:select", "mes:issue:create"],
            ct);

        if (materialId <= 0)
        {
            return [];
        }

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (hasWhScope && allowedWhIds.Count == 0)
        {
            return [];
        }

        if (hasWhScope && warehouseId is > 0 && !allowedWhIds.Contains(warehouseId.Value))
        {
            return [];
        }

        var mat = await db.Queryable<MdMaterial>().Where(m => m.Id == materialId).FirstAsync(ct);
        var isItemMaterial = mat is not null
            && string.Equals(
                MaterialControlTypes.Normalize(mat.ControlType),
                MaterialControlTypes.Item,
                StringComparison.OrdinalIgnoreCase);

        var kw = keyword?.Trim();
        var balances = await db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == materialId && b.OnHand > 0m)
            .WhereIF(!isItemMaterial, b => b.LotNo != "")
            .WhereIF(hasWhScope, b => allowedWhIds.Contains(b.WarehouseId))
            .WhereIF(warehouseId is > 0, b => b.WarehouseId == warehouseId!.Value)
            .WhereIF(!isItemMaterial && !string.IsNullOrEmpty(kw), b => b.LotNo.Contains(kw!))
            .ToListAsync(ct);

        var tenantId = ResolveTenantId();
        var selfReservedByDim = await LoadSelfReservedByDimAsync(tenantId, materialId, sourceDocType, sourceDocId, ct);

        var filtered = balances
            .Select(b =>
            {
                var dimKey = (b.MaterialId, b.WarehouseId, b.LocationId, InventoryLotHelper.NormalizeLotNo(b.LotNo));
                var selfReservedQty = selfReservedByDim.GetValueOrDefault(dimKey, 0m);
                var unlockedOnHand = b.OnHand - b.Locked;
                var effectiveAvailable = Math.Min(unlockedOnHand, b.Available + selfReservedQty);
                return (Balance: b, SelfReservedQty: selfReservedQty, EffectiveAvailable: effectiveAvailable, UnlockedOnHand: unlockedOnHand);
            })
            .Where(x => (isItemMaterial || !string.IsNullOrWhiteSpace(x.Balance.LotNo))
                        && x.UnlockedOnHand > 0m
                        && x.EffectiveAvailable > 0m)
            .ToList();

        if (filtered.Count == 0)
        {
            return [];
        }

        var whIds = filtered.Select(x => x.Balance.WarehouseId).Where(id => id > 0).Distinct().ToList();
        var locIds = filtered.Select(x => x.Balance.LocationId).Where(id => id > 0).Distinct().ToList();

        var whMap = whIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);
        var locMap = locIds.Count == 0
            ? []
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        if (isItemMaterial && !string.IsNullOrEmpty(kw))
        {
            filtered = filtered
                .Where(x =>
                {
                    var b = x.Balance;
                    whMap.TryGetValue(b.WarehouseId, out var w);
                    locMap.TryGetValue(b.LocationId, out var l);
                    return (!string.IsNullOrWhiteSpace(b.LotNo) && b.LotNo.Contains(kw, StringComparison.OrdinalIgnoreCase))
                           || (w?.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) == true)
                           || (w?.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) == true)
                           || (l?.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) == true)
                           || (l?.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) == true);
                })
                .ToList();

            if (filtered.Count == 0)
            {
                return [];
            }
        }

        return filtered
            .Select(x =>
            {
                var b = x.Balance;
                whMap.TryGetValue(b.WarehouseId, out var wh);
                locMap.TryGetValue(b.LocationId, out var loc);
                return new PdaAvailableLotDto
                {
                    MaterialId = b.MaterialId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    WarehouseId = b.WarehouseId,
                    WarehouseCode = wh?.Code ?? string.Empty,
                    WarehouseName = wh?.Name ?? string.Empty,
                    LocationId = b.LocationId,
                    LocationCode = loc?.Code ?? string.Empty,
                    LocationName = loc?.Name ?? string.Empty,
                    LotNo = (b.LotNo ?? string.Empty).Trim(),
                    OnHand = b.OnHand,
                    Available = x.EffectiveAvailable,
                    ReservedForSourceQty = x.SelfReservedQty,
                    ExpireDate = b.ExpireDate
                };
            })
            .OrderByDescending(x => x.ReservedForSourceQty > 0m ? 1 : 0)
            .ThenBy(x => x.ExpireDate.HasValue ? 0 : 1)
            .ThenBy(x => x.ExpireDate)
            .ThenBy(x => x.LotNo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.WarehouseCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.LocationCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<BarcodeDetailDto> GetBarcodeDetailAsync(string code, CancellationToken ct = default)
        => barcodeOperation.GetDetailAsync(Uri.UnescapeDataString(code), ct);

    public Task<ContainerDetailDto> GetContainerDetailAsync(string code, CancellationToken ct = default)
        => containerService.GetDetailAsync(Uri.UnescapeDataString(code), ct);

    public async Task<IReadOnlyList<PdaWarehouseOptionDto>> LookupWarehousesAsync(
        string? keyword = null,
        string? type = null,
        CancellationToken ct = default)
    {
        RequireActor();
        var kw = keyword?.Trim();
        var wt = type?.Trim();
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        var list = hasWhScope && allowedWhIds.Count == 0
            ? []
            : await db.Queryable<MdWarehouse>()
                .Where(w => w.Status == MasterDataStatus.Enabled)
                .WhereIF(hasWhScope, w => allowedWhIds.Contains(w.Id))
                .WhereIF(!string.IsNullOrEmpty(wt), w => w.Type == wt!)
                .WhereIF(!string.IsNullOrEmpty(kw), w => w.Code.Contains(kw!) || w.Name.Contains(kw!))
                .OrderBy(w => w.Code)
                .OrderBy(w => w.Id)
                .Take(200)
                .ToListAsync(ct);

        return list.Select(w => new PdaWarehouseOptionDto
        {
            Id = w.Id,
            Code = w.Code,
            Name = w.Name,
            Type = w.Type,
            LocationRequired = w.LocationRequired
        }).ToList();
    }

    public async Task<IReadOnlyList<PdaLocationOptionDto>> LookupLocationsAsync(
        long? warehouseId = null,
        string? keyword = null,
        CancellationToken ct = default)
    {
        RequireActor();
        var kw = keyword?.Trim();
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        var list = hasWhScope && allowedWhIds.Count == 0
            ? []
            : await db.Queryable<MdLocation>()
                .Where(l => l.Status == MasterDataStatus.Enabled)
                .WhereIF(hasWhScope, l => allowedWhIds.Contains(l.WarehouseId))
                .WhereIF(warehouseId is > 0, l => l.WarehouseId == warehouseId!.Value)
                .WhereIF(!string.IsNullOrEmpty(kw), l => l.Code.Contains(kw!) || l.Name.Contains(kw!))
                .OrderByDescending(l => l.IsDefault)
                .OrderBy(l => l.Code)
                .OrderBy(l => l.Id)
                .Take(300)
                .ToListAsync(ct);

        return list.Select(l => new PdaLocationOptionDto
        {
            Id = l.Id,
            WarehouseId = l.WarehouseId,
            Code = l.Code,
            Name = l.Name,
            Zone = l.Zone,
            IsDefault = l.IsDefault,
            IsFrozen = l.IsFrozen
        }).ToList();
    }

    public async Task<IReadOnlyList<PdaMaterialOptionDto>> LookupMaterialsAsync(
        string? keyword = null,
        string? controlType = null,
        CancellationToken ct = default)
    {
        RequireActor();
        var kw = keyword?.Trim();
        var ctFilter = string.IsNullOrWhiteSpace(controlType) ? null : MaterialControlTypes.Normalize(controlType);

        var list = await db.Queryable<MdMaterial>()
            .Where(m => m.Status == MasterDataStatus.Enabled)
            .WhereIF(!string.IsNullOrEmpty(ctFilter), m => m.ControlType == ctFilter!)
            .WhereIF(!string.IsNullOrEmpty(kw), m => m.Code.Contains(kw!) || m.Name.Contains(kw!))
            .OrderBy(m => m.Code)
            .OrderBy(m => m.Id)
            .Take(200)
            .ToListAsync(ct);

        var uomIds = list.Select(m => m.StockUomId).Where(id => id > 0).Distinct().ToList();
        var uomNames = uomIds.Count == 0
            ? []
            : (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToListAsync(ct))
                .ToDictionary(u => u.Id, u => u.Name);

        return list.Select(m => new PdaMaterialOptionDto
        {
            Id = m.Id,
            Code = m.Code,
            Name = m.Name,
            Spec = m.Spec,
            ControlType = m.ControlType,
            InspectMode = m.InspectMode,
            StockUomId = m.StockUomId,
            StockUomName = uomNames.TryGetValue(m.StockUomId, out var uName) ? uName : null,
            DefaultWarehouseId = m.DefaultWarehouseId,
            DefaultLocationId = m.DefaultLocationId
        }).ToList();
    }

    public async Task<PagedResult<PickListSummaryDto>> GetPickingTodosAsync(
        string? mode = null,
        long? warehouseId = null,
        string? keyword = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        await EnsurePermissionAsync(PickingPermissions.PickSelect, ct);
        var svc = RequirePickingService();

        var normalizedMode = mode?.Trim().ToLowerInvariant();
        if (normalizedMode == "pack")
        {
            return await svc.GetPageAsync(new PickListPageQuery
            {
                WarehouseId = warehouseId,
                Status = PickListStatuses.Picked,
                Keyword = keyword,
                Page = page,
                PageSize = pageSize
            }, ct);
        }

        var all = await svc.GetPageAsync(new PickListPageQuery
        {
            WarehouseId = warehouseId,
            Keyword = keyword,
            Page = 1,
            PageSize = 200
        }, ct);

        var allowedStatuses = normalizedMode == "pick"
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PickListStatuses.Released, PickListStatuses.Picking }
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PickListStatuses.Released, PickListStatuses.Picking, PickListStatuses.Picked };

        var filtered = all.Items
            .Where(x => allowedStatuses.Contains(x.Status))
            .ToList();

        page = page < 1 ? 1 : page;
        pageSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        return new PagedResult<PickListSummaryDto>
        {
            Items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            Total = filtered.Count,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<PickListDetailDto> GetPickingDetailAsync(long id, CancellationToken ct = default)
    {
        await EnsurePermissionAsync(PickingPermissions.PickSelect, ct);
        return await RequirePickingService().GetByIdAsync(id, ct);
    }

    public async Task<PdaCommandResponseDto<PickListDetailDto>> PickLineAsync(
        long id,
        PdaPickLineRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync(PickingPermissions.PickUpdate, ct);
        var svc = RequirePickingService();

        return await idempotencyService.ExecuteIdempotentAsync(
            PickingTables.PickList,
            "pda:pick-line",
            idempotencyKey,
            request.BizDedupKey,
            async () =>
            {
                var materialId = request.MaterialId;
                var barcodeId = request.BarcodeId;
                var barcodeCode = request.BarcodeCode;

                if (!string.IsNullOrWhiteSpace(request.ScanValue)
                    && barcodeId is not > 0
                    && string.IsNullOrWhiteSpace(barcodeCode)
                    && materialId is not > 0)
                {
                    var resolved = await scanResolver.ResolveAsync(request.ScanValue.Trim(), ct);
                    if (!resolved.Matched)
                    {
                        throw new BizException("未识别的物料或条码编码", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }

                    if (string.Equals(resolved.Kind, ScanResolveKinds.Material, StringComparison.OrdinalIgnoreCase)
                        && resolved.Material is not null)
                    {
                        materialId = resolved.Material.Id;
                    }
                    else if (resolved.Barcode is not null)
                    {
                        barcodeId = resolved.Barcode.Id;
                        barcodeCode = resolved.Barcode.Code;
                    }
                    else
                    {
                        throw new BizException("请扫描物料或条码标签确认拣货", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }
                }

                return await svc.PickLineAsync(id, new PickLineRequest
                {
                    LineId = request.LineId,
                    Qty = request.Qty,
                    LocationId = request.LocationId,
                    LocationCode = request.LocationCode,
                    MaterialId = materialId,
                    BarcodeId = barcodeId,
                    BarcodeCode = barcodeCode,
                    LotNo = request.LotNo
                }, ct);
            },
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<PickListDetailDto>> ReportPickShortageAsync(
        long id,
        PdaPickShortageRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync(PickingPermissions.PickUpdate, ct);
        var svc = RequirePickingService();

        return await idempotencyService.ExecuteIdempotentAsync(
            PickingTables.PickList,
            "pda:pick-shortage",
            idempotencyKey,
            request.BizDedupKey,
            () => svc.ReportShortageAsync(id, new ReportShortageRequest
            {
                LineId = request.LineId,
                ShortQty = request.ShortQty,
                Reason = request.Reason,
                CreateTask = request.CreateTask,
                TaskAssigneeId = request.TaskAssigneeId
            }, ct),
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<PickListDetailDto>> PackPickListAsync(
        long id,
        PdaPickPackRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync(PickingPermissions.PickUpdate, ct);
        var svc = RequirePickingService();

        return await idempotencyService.ExecuteIdempotentAsync(
            PickingTables.PickList,
            "pda:pick-pack",
            idempotencyKey,
            request.BizDedupKey,
            () => svc.PackAsync(id, new PackPickListRequest
            {
                PackageNo = request.PackageNo,
                Carrier = request.Carrier,
                TrackingNo = request.TrackingNo,
                WeightKg = request.WeightKg,
                BoxCount = request.BoxCount,
                PackedItems = request.PackedItems,
                Remark = request.Remark
            }, ct),
            response,
            ct);
    }

    private IPickingService RequirePickingService()
        => pickingService ?? throw new BizException("拣货服务未注册", StatusCodes.Status503ServiceUnavailable, StatusCodes.Status503ServiceUnavailable);

    // ==================== 上架推荐与补货移库（B2-01 / B2-02） ====================

    public async Task<PutawayRecommendResultDto> RecommendPutawayAsync(
        PdaPutawayRecommendRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync(PutawayReplenishPermissions.PutawaySelect, ct);
        return await RequirePutawayStrategyService().RecommendLocationAsync(new PutawayRecommendRequest
        {
            WarehouseId = request.WarehouseId,
            MaterialId = request.MaterialId,
            LotNo = request.LotNo,
            Qty = request.Qty,
            ContainerTypeId = request.ContainerTypeId,
            ExcludeLocationId = request.ExcludeLocationId
        }, ct);
    }

    public async Task<PdaCommandResponseDto<ConfirmPutawayResultDto>> ConfirmPutawayAsync(
        PdaPutawayConfirmRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync(PutawayReplenishPermissions.PutawayUpdate, ct);
        var svc = RequirePutawayStrategyService();

        return await idempotencyService.ExecuteIdempotentAsync(
            PutawayReplenishTables.PutawayLog,
            "pda:putaway:confirm",
            idempotencyKey,
            request.BizDedupKey,
            () => svc.ConfirmPutawayAsync(new ConfirmPutawayRequest
            {
                WarehouseId = request.WarehouseId,
                MaterialId = request.MaterialId,
                LotNo = request.LotNo,
                Qty = request.Qty,
                FromLocationId = request.FromLocationId,
                FromLocationCode = request.FromLocationCode,
                MatchedRuleId = request.MatchedRuleId,
                RecommendedLocationId = request.RecommendedLocationId,
                RecommendedLocationCode = request.RecommendedLocationCode,
                ActualLocationId = request.ActualLocationId,
                ActualLocationCode = request.ActualLocationCode,
                OverrideReason = request.OverrideReason,
                SourcePage = string.IsNullOrWhiteSpace(request.SourcePage) ? "pda_putaway" : request.SourcePage,
                SourceNo = request.SourceNo,
                Barcodes = request.Barcodes,
                IdempotencyKey = idempotencyKey,
                Remark = request.Remark
            }, ct),
            response,
            ct);
    }

    public async Task<PagedResult<ReplenishTaskDto>> GetReplenishmentTodosAsync(
        long? warehouseId = null,
        string? status = null,
        string? keyword = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        await EnsurePermissionAsync(PutawayReplenishPermissions.ReplenishSelect, ct);
        return await RequireReplenishmentService().GetTasksAsync(new ReplenishTaskPageQuery
        {
            WarehouseId = warehouseId,
            Status = string.IsNullOrWhiteSpace(status)
                ? $"{ReplenishTaskStatuses.Open},{ReplenishTaskStatuses.InProgress}"
                : status,
            Keyword = keyword,
            Page = page,
            PageSize = pageSize
        }, ct);
    }

    public async Task<PdaCommandResponseDto<ReplenishTaskDto>> ExecuteReplenishmentTaskAsync(
        long id,
        PdaReplenishExecuteRequest request,
        string idempotencyKey,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsurePermissionAsync(PutawayReplenishPermissions.ReplenishUpdate, ct);
        var svc = RequireReplenishmentService();

        return await idempotencyService.ExecuteIdempotentAsync(
            PutawayReplenishTables.ReplenishTask,
            "pda:replenish:execute",
            idempotencyKey,
            request.BizDedupKey,
            () => svc.ExecuteTaskAsync(id, new ExecuteReplenishTaskRequest
            {
                FromLocationId = request.FromLocationId,
                FromLocationCode = request.FromLocationCode,
                ToLocationId = request.ToLocationId,
                ToLocationCode = request.ToLocationCode,
                Qty = request.Qty,
                LotNo = request.LotNo,
                Barcodes = request.Barcodes,
                IdempotencyKey = idempotencyKey,
                Remark = request.Remark
            }, ct),
            response,
            ct);
    }

    private IPutawayStrategyService RequirePutawayStrategyService()
        => putawayStrategyService ?? throw new BizException("上架策略服务未注册", StatusCodes.Status503ServiceUnavailable, StatusCodes.Status503ServiceUnavailable);

    private IReplenishmentService RequireReplenishmentService()
        => replenishmentService ?? throw new BizException("补货服务未注册", StatusCodes.Status503ServiceUnavailable, StatusCodes.Status503ServiceUnavailable);

    // ==================== 内部辅助逻辑 ====================

    private async Task<List<MenuTreeNodeDto>> LoadMobileMenusAsync(
        SysUser user,
        long tenantId,
        bool enableMes,
        CancellationToken ct)
    {
        var rawNavMenus = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted
                     && m.Type != MenuType.Button
                     && m.Visible
                     && (m.Client == MenuClient.Mobile || m.Client == MenuClient.All))
            .ToListAsync(ct);

        var allNavMenus = MesFeatureGuard.FilterMenusIfDisabled(rawNavMenus, enableMes).ToList();

        HashSet<long>? tenantMenuIds = null;
        if (!user.IsSuperAdmin)
        {
            var tIds = await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenantId && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(ct);
            tenantMenuIds = tIds.ToHashSet();
        }

        var scoped = allNavMenus
            .Where(m => tenantMenuIds is null || tenantMenuIds.Contains(m.Id))
            .ToList();

        if (user.IsSuperAdmin || user.IsTenantAdmin)
        {
            return MenuTreeBuilder.BuildTree(scoped);
        }

        var activeRoleIds = await db.Queryable<SysUserRole>()
            .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id)
            .Where((ur, r) => !ur.IsDeleted && !r.IsDeleted
                              && ur.UserId == user.Id && ur.TenantId == tenantId
                              && r.TenantId == tenantId && r.Status == 1)
            .Select((ur, r) => r.Id)
            .ToListAsync(ct);

        if (activeRoleIds.Count == 0)
        {
            return [];
        }

        var roleMenuIds = (await db.Queryable<SysRoleMenu>()
                .Where(rm => !rm.IsDeleted && rm.TenantId == tenantId && activeRoleIds.Contains(rm.RoleId))
                .Select(rm => rm.MenuId)
                .ToListAsync(ct))
            .ToHashSet();

        var byId = scoped.ToDictionary(m => m.Id);
        var included = new HashSet<long>();
        foreach (var menu in scoped)
        {
            if (!roleMenuIds.Contains(menu.Id))
            {
                continue;
            }

            var cursor = menu;
            while (cursor is not null && included.Add(cursor.Id))
            {
                cursor = cursor.ParentId != 0 && byId.TryGetValue(cursor.ParentId, out var parent)
                    ? parent
                    : null;
            }
        }

        return MenuTreeBuilder.BuildTree(scoped.Where(m => included.Contains(m.Id)));
    }

    private static IReadOnlyList<PdaMenuGroupDto> BuildFeatureGroups(SysUser user, IReadOnlySet<string> perms)
    {
        bool CanAccess(string? perm)
            => string.IsNullOrWhiteSpace(perm) || user.IsSuperAdmin || user.IsTenantAdmin || perms.Contains(perm);

        PdaFeatureItemDto Item(string key, string title, string? docType, string route, string? perm)
            => new()
            {
                Key = key,
                Title = title,
                DocType = docType,
                Route = route,
                PermissionCode = perm,
                Allowed = CanAccess(perm)
            };

        return
        [
            new PdaMenuGroupDto
            {
                Code = "inbound",
                Title = "收货入库",
                Items =
                [
                    Item("pur_receive", "采购暂收", "pur_receive", "/purchase?tab=receive", "lc:pur_receive:create"),
                    Item("pur_receipt", "采购入库", "pur_receipt", "/purchase?tab=receipt", "lc:pur_receipt:create"),
                    Item("pur_temp_receipt", "暂收入库", "pur_temp_receipt", "/purchase?tab=temp", "lc:pur_temp_receipt:create"),
                    Item("pur_iqc", "来料检验", "pur_iqc", "/purchase?tab=iqc", "lc:pur_iqc:select"),
                    Item("oth_in", "其他入库", "oth_in", "/other-scrap?tab=in", "lc:oth_in:create")
                ]
            },
            new PdaMenuGroupDto
            {
                Code = "outbound",
                Title = "发货退货",
                Items =
                [
                    Item("wms_pick", "拣货打包", "wms_pick_list", "/work/picking", PickingPermissions.PickSelect),
                    Item("sal_delivery", "销售发货", "sal_delivery", "/sales?tab=delivery", "lc:sal_delivery:create"),
                    Item("sal_return", "销售退货", "sal_return", "/sales?tab=return", "lc:sal_return:create"),
                    Item("pur_return", "采购退货", "pur_return", "/purchase?tab=return", "lc:pur_return:create"),
                    Item("oth_out", "其他出库", "oth_out", "/other-scrap?tab=out", "lc:oth_out:create")
                ]
            },
            new PdaMenuGroupDto
            {
                Code = "warehouse",
                Title = "库内作业",
                Items =
                [
                    Item("wms_putaway_replenish", "上架与补货", "wms_replenish_task", "/work/putaway-replenish", PutawayReplenishPermissions.PutawaySelect),
                    Item("inv_move", "同仓移库", "inv_move", "/move-transfer?tab=move", "lc:inv_move:create"),
                    Item("inv_transfer", "仓间调拨", "inv_transfer", "/move-transfer?tab=transfer", "lc:inv_transfer:select"),
                    Item("inv_scrap", "报废执行", "inv_scrap", "/other-scrap?tab=scrap", "lc:inv_scrap:create"),
                    Item("stk_plan", "盘点录入", "stk_plan", "/stocktake", "lc:stk_plan:select")
                ]
            },
            new PdaMenuGroupDto
            {
                Code = "barcode_container",
                Title = "条码与容器",
                Items =
                [
                    Item("scan", "扫码解析", null, "/scan", null),
                    Item("barcode", "条码现场作业", null, "/barcode", "barcode:barcode:select"),
                    Item("container", "容器装拆转", null, "/container", "barcode:container:update")
                ]
            },
            new PdaMenuGroupDto
            {
                Code = "query",
                Title = "现场查询",
                Items =
                [
                    Item("inventory", "现存量与履历", null, "/inventory", "inv:balance:select")
                ]
            }
        ];
    }

    private Task<T> ReadParamWithFallbackAsync<T>(string key, T fallback, CancellationToken ct)
        => ReadParamWithFallbackAsync(key, ParamResolveContext.Empty, fallback, ct);

    private async Task<T> ReadParamWithFallbackAsync<T>(string key, ParamResolveContext ctx, T fallback, CancellationToken ct)
    {
        try
        {
            return await paramResolver.GetAsync<T>(key, ctx, ct);
        }
        catch (BizException)
        {
            return fallback;
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }

    private static void NormalizeScrapDocumentFields(DocumentAggregate doc)
    {
        PromoteExtraAlias(doc.ExtraFields, "scrapType", "scrap_type");
        PromoteExtraAlias(doc.ExtraFields, "scrapReason", "scrap_reason");
        PromoteExtraAlias(doc.ExtraFields, "disposalMode", "disposal_mode");

        var headerReason = ReadExtraString(doc.ExtraFields, "scrap_reason");
        foreach (var line in doc.Lines)
        {
            PromoteExtraAlias(line.ExtraFields, "scrapReason", "scrap_reason");
            var lineReason = ReadExtraString(line.ExtraFields, "scrap_reason");
            if (string.IsNullOrWhiteSpace(lineReason) && !string.IsNullOrWhiteSpace(headerReason))
            {
                line.ExtraFields["scrap_reason"] = headerReason;
            }
        }
    }

    private static void PromoteExtraAlias(Dictionary<string, object?> dict, string aliasKey, string canonicalKey)
    {
        if (dict.TryGetValue(canonicalKey, out var existing) && existing is not null)
        {
            return;
        }

        if (dict.TryGetValue(aliasKey, out var aliasVal) && aliasVal is not null)
        {
            dict[canonicalKey] = aliasVal;
        }
    }

    private static string? ReadExtraString(IReadOnlyDictionary<string, object?> dict, string key)
    {
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && kv.Value is not null)
            {
                var text = Convert.ToString(kv.Value, CultureInfo.InvariantCulture)?.Trim();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
        }
        return null;
    }

    private async Task<(HashSet<long> MaterialIds, string? ExpectedLotNo)> ResolveExpectedMaterialContextAsync(
        PdaScanRequest request,
        CancellationToken ct)
    {
        var expectedIds = new HashSet<long>();
        var expectedLot = string.IsNullOrWhiteSpace(request.ExpectedLotNo) ? null : request.ExpectedLotNo.Trim();

        if (request.ExpectedMaterialId is > 0)
        {
            expectedIds.Add(request.ExpectedMaterialId.Value);
            return (expectedIds, expectedLot);
        }

        string? lookupType = null;
        long? lookupId = null;
        if (!string.IsNullOrWhiteSpace(request.SourceDocType) && request.SourceDocId is > 0)
        {
            lookupType = request.SourceDocType.Trim();
            lookupId = request.SourceDocId.Value;
        }
        else if (!string.IsNullOrWhiteSpace(request.GetEffectiveDocType()) && request.GetEffectiveDocumentId() is > 0)
        {
            lookupType = request.GetEffectiveDocType();
            lookupId = request.GetEffectiveDocumentId();
        }

        if (lookupType is not null && lookupId is > 0 && docTypeRegistry.TryGet(lookupType, out _))
        {
            var doc = await documentCommands.GetByIdAsync(lookupType, lookupId.Value, ct);
            if (doc is not null)
            {
                if (request.LineId is > 0)
                {
                    var line = doc.Lines.FirstOrDefault(l => l.Id == request.LineId.Value);
                    if (line is not null)
                    {
                        expectedIds.Add(line.MaterialId);
                        if (expectedLot is null && !string.IsNullOrWhiteSpace(line.LotNo))
                        {
                            expectedLot = line.LotNo.Trim();
                        }
                        return (expectedIds, expectedLot);
                    }
                }

                foreach (var line in doc.Lines)
                {
                    if (line.MaterialId > 0)
                    {
                        expectedIds.Add(line.MaterialId);
                    }
                }
            }
        }

        return (expectedIds, expectedLot);
    }

    private async Task<string?> CheckExpectedMaterialMismatchAsync(
        ScanResolveResultDto resolved,
        HashSet<long> expectedMaterialIds,
        CancellationToken ct)
    {
        if (string.Equals(resolved.Kind, ScanResolveKinds.Material, StringComparison.OrdinalIgnoreCase)
            && resolved.Material is not null)
        {
            if (!expectedMaterialIds.Contains(resolved.Material.Id))
            {
                return $"扫到的物料是 {resolved.Material.Code}（{resolved.Material.Name}），与订单物料不符";
            }
            return null;
        }

        List<BcBarcodeDto> items = string.Equals(resolved.Kind, ScanResolveKinds.Container, StringComparison.OrdinalIgnoreCase)
            ? resolved.ExpandedBarcodes.ToList()
            : resolved.Barcode is not null ? [resolved.Barcode] : [];

        if (items.Count == 0)
        {
            return null;
        }

        var missingCodeMatIds = items
            .Where(b => b.MaterialId is > 0 && (string.IsNullOrWhiteSpace(b.MaterialCode) || string.IsNullOrWhiteSpace(b.MaterialName)))
            .Select(b => b.MaterialId!.Value)
            .Distinct()
            .ToList();

        var matMap = missingCodeMatIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>().Where(m => missingCodeMatIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        foreach (var bc in items)
        {
            if (bc.MaterialId is > 0 && expectedMaterialIds.Contains(bc.MaterialId.Value))
            {
                continue;
            }

            var matCode = bc.MaterialCode;
            var matName = bc.MaterialName;
            if (bc.MaterialId is > 0 && matMap.TryGetValue(bc.MaterialId.Value, out var mat))
            {
                matCode ??= mat.Code;
                matName ??= mat.Name;
            }

            matCode ??= bc.MaterialId?.ToString(CultureInfo.InvariantCulture) ?? "未知物料";
            matName ??= matCode;
            return $"扫到的物料是 {matCode}（{matName}），与订单物料不符";
        }

        return null;
    }

    private static string? CheckExpectedLotMismatch(ScanResolveResultDto resolved, string expectedLotNo)
    {
        List<BcBarcodeDto> items = string.Equals(resolved.Kind, ScanResolveKinds.Container, StringComparison.OrdinalIgnoreCase)
            ? resolved.ExpandedBarcodes.ToList()
            : resolved.Barcode is not null ? [resolved.Barcode] : [];

        foreach (var bc in items)
        {
            var actualLot = bc.LotNo?.Trim() ?? string.Empty;
            if (!string.Equals(actualLot, expectedLotNo, StringComparison.Ordinal))
            {
                return $"扫到的批号是 {(string.IsNullOrEmpty(actualLot) ? "空" : actualLot)}，与订单批号「{expectedLotNo}」不符";
            }
        }

        return null;
    }

    private async Task<string?> CheckPurchaseDedupForScanAsync(
        PdaScanRequest request,
        ScanResolveResultDto resolved,
        CancellationToken ct)
    {
        var ids = new List<long>();
        var codes = new List<string>();
        var containers = new List<string>();

        if (resolved.Barcode is not null)
        {
            ids.Add(resolved.Barcode.Id);
            codes.Add(resolved.Barcode.Code);
        }

        if (resolved.Container is not null)
        {
            containers.Add(resolved.Container.Code);
        }

        foreach (var exp in resolved.ExpandedBarcodes)
        {
            ids.Add(exp.Id);
            codes.Add(exp.Code);
        }

        return await bizDedupService.CheckScanConflictAsync(
            request.GetEffectiveDocType()!,
            ids,
            codes,
            containers,
            request.GetEffectiveDocumentId(),
            request.SourceDocType,
            request.SourceDocId,
            ct);
    }

    private async Task EnsureSourceDocLinksForPdaDocumentAsync(
        string targetPageCode,
        DocumentAggregate savedDoc,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_doc_link", false))
        {
            return;
        }

        var sourcedLines = savedDoc.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.SourcePage) && l.SourceId is > 0)
            .ToList();
        if (sourcedLines.Count == 0)
        {
            return;
        }

        var tenantId = savedDoc.TenantId > 0 ? savedDoc.TenantId : ResolveTenantId();
        var userId = currentUser.UserId ?? 0;
        var now = DateTime.UtcNow;

        var fromPages = sourcedLines
            .Select(l => l.SourcePage!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ruleCodeByFromPage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (db.DbMaintenance.IsAnyTable("lc_transition", false))
        {
            var rules = await db.Queryable<LcTransition>()
                .Where(t => !t.IsDeleted && t.Enabled && t.TargetPage == targetPageCode && fromPages.Contains(t.SourcePage))
                .OrderBy(t => t.Sort)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            foreach (var r in rules)
            {
                ruleCodeByFromPage.TryAdd(r.SourcePage, r.Code);
            }
        }

        var existingLinks = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == tenantId
                     && !l.IsDeleted
                     && l.IsActive
                     && !l.IsSuperseded
                     && l.ToPage == targetPageCode
                     && l.ToId == savedDoc.Id)
            .ToListAsync(ct);

        var existingKeys = existingLinks
            .Select(l => (l.FromPage.ToLowerInvariant(), l.FromId, l.FromLineId ?? 0L, l.ToLineId ?? 0L))
            .ToHashSet();

        var toInsert = new List<LcDocLink>();
        foreach (var line in sourcedLines)
        {
            var fromPage = line.SourcePage!.Trim();
            var fromId = line.SourceId!.Value;
            var key = (fromPage.ToLowerInvariant(), fromId, line.SourceLineId ?? 0L, line.Id);
            if (!existingKeys.Add(key))
            {
                continue;
            }

            ruleCodeByFromPage.TryGetValue(fromPage, out var ruleCode);
            toInsert.Add(new LcDocLink
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                FromPage = fromPage,
                FromId = fromId,
                FromLineId = line.SourceLineId,
                ToPage = targetPageCode,
                ToId = savedDoc.Id,
                ToLineId = line.Id,
                Qty = line.Qty,
                RuleCode = ruleCode,
                Action = "pda_submit",
                IsActive = true
            });
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }
    }

    private static string? CheckBarcodeFlowStatusForOperation(BcBarcodeDto bc, string docType, string? scene)
    {
        var normalizedType = docType.Trim().ToLowerInvariant();
        var flow = BarcodeFlowStatuses.Normalize(bc.FlowStatus);
        var normalizedScene = scene?.Trim().ToLowerInvariant();

        switch (normalizedType)
        {
            case "pur_receive":
                if (flow is not (BarcodeFlowStatuses.Created or BarcodeFlowStatuses.Issued))
                {
                    return $"条码「{bc.Code}」当前状态为「{FormatFlowStatusLabel(flow)}」，暂收仅允许未入库条码";
                }
                return null;

            case "pur_receipt":
            case "pur_temp_receipt":
            case "oth_in":
            case "sal_return":
            case "stk_adjust":
                if (flow == BarcodeFlowStatuses.InStock)
                {
                    return $"条码「{bc.Code}」已在库，不能重复入库";
                }
                if (flow == BarcodeFlowStatuses.InTransit)
                {
                    return $"条码「{bc.Code}」处于在途状态，请走调入确认";
                }
                if (flow is not (BarcodeFlowStatuses.Created or BarcodeFlowStatuses.Received or BarcodeFlowStatuses.Issued))
                {
                    return $"条码「{bc.Code}」当前状态为「{FormatFlowStatusLabel(flow)}」，不允许入库作业";
                }
                return null;

            case "inv_transfer" when normalizedScene == "transfer_in":
                if (flow != BarcodeFlowStatuses.InTransit)
                {
                    return $"条码「{bc.Code}」当前状态为「{FormatFlowStatusLabel(flow)}」，调入确认仅允许在途条码";
                }
                return null;

            case "sal_delivery":
            case "pur_return":
            case "oth_out":
            case "inv_scrap":
            case "inv_move":
            case "inv_transfer":
                if (flow != BarcodeFlowStatuses.InStock)
                {
                    return $"条码「{bc.Code}」尚未入库（当前状态：{FormatFlowStatusLabel(flow)}），不允许出库/移库";
                }
                return null;

            default:
                return null;
        }
    }

    private static string FormatFlowStatusLabel(string flowStatus)
        => BarcodeFlowStatuses.Normalize(flowStatus) switch
        {
            BarcodeFlowStatuses.Created => "创建",
            BarcodeFlowStatuses.Received => "暂收",
            BarcodeFlowStatuses.InStock => "在库",
            BarcodeFlowStatuses.InTransit => "在途",
            BarcodeFlowStatuses.Issued => "已出库",
            _ => flowStatus
        };

    private static string ResolveErrorGuidance(string errorCode)
        => errorCode switch
        {
            "unknown" => "请确认扫码枪输入模式及条码是否已在系统档案/条码中心维护；无条码物料可点击下方「无码手填」录入数量。",
            "duplicate_container" => "该容器在本单已扫描过，请勿重复扫同一整箱；如需调整请先在已扫明细中移除后再扫。",
            "duplicate_barcode" => "该条码已在已扫明细中，请扫描下一包标签；如需修正数量请移步条码拆分或移除后重扫。",
            "container_disabled" => "该容器处于停用状态，请更换其他在用容器或在容器管理中恢复启用。",
            "container_held" => "该容器已被挂起冻结，请联系仓库管理员或质检人员解挂后再继续。",
            "empty_container" => "该容器尚未装载任何物料条码，请先装箱或直接扫描单品/批号条码。",
            "barcode_void" => "该条码已作废，请撕除旧标签；如为正常物料请在现场作业补打或重新生码。",
            "barcode_held" => "该条码已被挂起，请先解除挂起后再扫入过账。",
            "barcode_flow_status_invalid" => "条码当前流转状态不符合本作业要求，请检查是否选错页签、扫错已出库/未入库条码。",
            "material_mismatch" => "该物料与当前所选单据明细不一致，请核对实物编码或切换到匹配的业务单据。",
            "lot_mismatch" => "批次号与单据指定批次不一致，请核对标签批号或联系计划员确认。",
            "barcode_used_in_other_doc" => "该条码已被其他未完成单据占用，请先提交或关闭原草稿单据后再试。",
            "warehouse_disabled" => "该仓库已停用，请改扫其他启用中的仓库编码或使用下方下拉框选择。",
            "location_disabled" => "该库位已停用，请更换其他启用库位或联系管理员。",
            "location_frozen" => "该库位当前已冻结（可能在盘点或锁定中），请更换其他未冻结库位完成作业。",
            "inspect_required" => "该物料免检配置为需检或严控，请先生成并完成来料检验(IQC)，再依据合格数量办理采购入库。",
            "lot_required" => "批次管控物料出库/领料必须指定批号，请扫描具体批次标签、输入批号或点击「选批出库」。",
            "unit_barcode_required" => "单品管控物料出库/领料必须指定单品序列号，请扫描具体单品条码标签。",
            "gate_rejected" => "单据业务门禁校验未通过，请根据上方提示核对单据状态、可操作余量或仓库库位后重试。",
            _ => "请核对条码、仓库库位及当前单据信息后重新扫描。"
        };

    private static bool IsOutboundLotOrUnitRequiredDocType(string? docType)
        => !string.IsNullOrWhiteSpace(docType)
           && docType.Trim().ToLowerInvariant() is "sal_delivery" or "oth_out" or "inv_scrap" or "inv_move" or "inv_transfer" or "mes_prod_issue";

    private async Task<Dictionary<(long MaterialId, long WarehouseId, long LocationId, string LotNo), decimal>> LoadSelfReservedByDimAsync(
        long tenantId,
        long? materialId,
        string? sourceDocType,
        long? sourceDocId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceDocType)
            || sourceDocId is not > 0
            || !db.DbMaintenance.IsAnyTable("inv_reservation", false))
        {
            return [];
        }

        var normalizedSourceDocType = sourceDocType.Trim();
        var rows = await db.Queryable<InvReservation>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.Status == InventoryReservationStatuses.Active
                        && r.SourceId == sourceDocId.Value)
            .WhereIF(materialId is > 0, r => r.MaterialId == materialId!.Value)
            .ToListAsync(ct);

        return rows
            .Where(r => string.Equals(r.SourcePage?.Trim(), normalizedSourceDocType, StringComparison.OrdinalIgnoreCase)
                        && r.RemainingQty > 0m)
            .GroupBy(r => (r.MaterialId, r.WarehouseId, r.LocationId, InventoryLotHelper.NormalizeLotNo(r.LotNo)))
            .ToDictionary(g => g.Key, g => g.Sum(x => Math.Max(0m, x.ReservedQty - x.ConsumedQty - x.ReleasedQty)));
    }

    private async Task<PdaScanCheckResultDto?> TryBuildLotScanResultAsync(
        string raw,
        PdaScanRequest request,
        CancellationToken ct)
    {
        var rawTrimmed = raw.Trim();
        var (expectedMaterialIds, expectedLotNo) = await ResolveExpectedMaterialContextAsync(request, ct);
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (hasWhScope && allowedWhIds.Count == 0)
        {
            return null;
        }

        if (hasWhScope && request.WarehouseId is > 0 && !allowedWhIds.Contains(request.WarehouseId.Value))
        {
            return null;
        }

        var candidates = await db.Queryable<InvBalance>()
            .Where(b => b.OnHand > 0m && b.LotNo != "")
            .WhereIF(hasWhScope, b => allowedWhIds.Contains(b.WarehouseId))
            .WhereIF(request.WarehouseId is > 0, b => b.WarehouseId == request.WarehouseId!.Value)
            .WhereIF(expectedMaterialIds.Count > 0, b => expectedMaterialIds.Contains(b.MaterialId))
            .ToListAsync(ct);

        var tenantId = ResolveTenantId();
        var selfReservedByDim = await LoadSelfReservedByDimAsync(tenantId, null, request.SourceDocType, request.SourceDocId, ct);

        var matchedEntry = candidates
            .Select(b =>
            {
                var dimKey = (b.MaterialId, b.WarehouseId, b.LocationId, InventoryLotHelper.NormalizeLotNo(b.LotNo));
                var selfReservedQty = selfReservedByDim.GetValueOrDefault(dimKey, 0m);
                var unlockedOnHand = b.OnHand - b.Locked;
                var effectiveAvailable = Math.Min(unlockedOnHand, b.Available + selfReservedQty);
                return (Balance: b, SelfReservedQty: selfReservedQty, EffectiveAvailable: effectiveAvailable, UnlockedOnHand: unlockedOnHand);
            })
            .Where(x => x.UnlockedOnHand > 0m
                        && x.EffectiveAvailable > 0m
                        && string.Equals(x.Balance.LotNo?.Trim(), rawTrimmed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.SelfReservedQty > 0m ? 1 : 0)
            .ThenBy(x => x.Balance.ExpireDate.HasValue ? 0 : 1)
            .ThenBy(x => x.Balance.ExpireDate)
            .ThenByDescending(x => x.EffectiveAvailable)
            .ThenBy(x => x.Balance.Id)
            .FirstOrDefault();

        var matched = matchedEntry.Balance;
        if (matched is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(expectedLotNo)
            && !string.Equals(matched.LotNo.Trim(), expectedLotNo.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new PdaScanCheckResultDto
            {
                Valid = false,
                Matched = true,
                ErrorCode = "lot_mismatch",
                Reason = $"扫到的批号是 {matched.LotNo.Trim()}，与订单批号「{expectedLotNo.Trim()}」不符",
                Guidance = ResolveErrorGuidance("lot_mismatch"),
                RawValue = rawTrimmed,
                Kind = ScanResolveKinds.Lot
            };
        }

        var mat = await db.Queryable<MdMaterial>().Where(m => m.Id == matched.MaterialId).FirstAsync(ct);
        var wh = matched.WarehouseId > 0
            ? await db.Queryable<MdWarehouse>().Where(w => w.Id == matched.WarehouseId).FirstAsync(ct)
            : null;
        var loc = matched.LocationId > 0
            ? await db.Queryable<MdLocation>().Where(l => l.Id == matched.LocationId).FirstAsync(ct)
            : null;
        MdUom? stockUom = mat is { StockUomId: > 0 }
            ? await db.Queryable<MdUom>().Where(u => u.Id == mat.StockUomId).FirstAsync(ct)
            : null;

        long? matchedLineId = request.LineId is > 0 ? request.LineId : null;
        var effDocId = request.GetEffectiveDocumentId();
        if (matchedLineId is null && effDocId is > 0)
        {
            var doc = await documentCommands.GetByIdAsync("sal_delivery", effDocId.Value, ct);
            matchedLineId = doc?.Lines.FirstOrDefault(l => l.MaterialId == matched.MaterialId)?.Id;
        }

        var lotDto = new PdaAvailableLotDto
        {
            MaterialId = matched.MaterialId,
            MaterialCode = mat?.Code ?? string.Empty,
            MaterialName = mat?.Name ?? string.Empty,
            WarehouseId = matched.WarehouseId,
            WarehouseCode = wh?.Code ?? string.Empty,
            WarehouseName = wh?.Name ?? string.Empty,
            LocationId = matched.LocationId,
            LocationCode = loc?.Code ?? string.Empty,
            LocationName = loc?.Name ?? string.Empty,
            LotNo = matched.LotNo.Trim(),
            OnHand = matched.OnHand,
            Available = matchedEntry.EffectiveAvailable,
            ReservedForSourceQty = matchedEntry.SelfReservedQty,
            ExpireDate = matched.ExpireDate
        };

        return new PdaScanCheckResultDto
        {
            Valid = true,
            Matched = true,
            RawValue = rawTrimmed,
            Kind = ScanResolveKinds.Lot,
            Lot = lotDto,
            Material = mat is null
                ? null
                : new ScanMaterialDto
                {
                    Id = mat.Id,
                    Code = mat.Code,
                    Name = mat.Name,
                    Spec = mat.Spec,
                    Model = mat.Model,
                    ControlType = mat.ControlType,
                    InspectMode = mat.InspectMode,
                    StockUomId = mat.StockUomId,
                    StockUomCode = stockUom?.Code,
                    StockUomName = stockUom?.Name,
                    Status = mat.Status
                },
            Warehouse = wh is null
                ? null
                : new ScanWarehouseDto
                {
                    Id = wh.Id,
                    Code = wh.Code,
                    Name = wh.Name,
                    Type = wh.Type,
                    LocationRequired = wh.LocationRequired,
                    Status = wh.Status
                },
            Location = loc is null
                ? null
                : new ScanLocationDto
                {
                    Id = loc.Id,
                    Code = loc.Code,
                    Name = loc.Name,
                    WarehouseId = loc.WarehouseId,
                    WarehouseCode = wh?.Code,
                    WarehouseName = wh?.Name,
                    Zone = loc.Zone,
                    IsDefault = loc.IsDefault,
                    IsFrozen = loc.IsFrozen,
                    Status = loc.Status
                },
            MatchedLineId = matchedLineId
        };
    }

    private async Task<string?> CheckTempReceiptInspectRequiredAsync(
        PdaScanRequest request,
        ScanResolveResultDto resolved,
        CancellationToken ct)
    {
        var matIds = new HashSet<long>();
        if (resolved.Material is { Id: > 0 })
        {
            matIds.Add(resolved.Material.Id);
        }
        if (resolved.Barcode?.MaterialId is > 0)
        {
            matIds.Add(resolved.Barcode.MaterialId.Value);
        }
        foreach (var exp in resolved.ExpandedBarcodes)
        {
            if (exp.MaterialId is > 0)
            {
                matIds.Add(exp.MaterialId.Value);
            }
        }

        if (matIds.Count == 0)
        {
            return null;
        }

        var mats = await db.Queryable<MdMaterial>()
            .Where(m => matIds.Contains(m.Id))
            .ToListAsync(ct);

        var badMats = mats
            .Where(m =>
            {
                var mode = MaterialInspectModes.Normalize(m.InspectMode);
                return mode is MaterialInspectModes.Required or MaterialInspectModes.Strict;
            })
            .ToList();

        if (badMats.Count == 0)
        {
            return null;
        }

        var badMatIds = badMats.Select(m => m.Id).ToHashSet();
        var badMatMap = badMats.ToDictionary(m => m.Id);

        string? lookupType = null;
        long? lookupId = null;
        if (!string.IsNullOrWhiteSpace(request.SourceDocType) && request.SourceDocId is > 0)
        {
            lookupType = request.SourceDocType.Trim();
            lookupId = request.SourceDocId.Value;
        }
        else if (!string.IsNullOrWhiteSpace(request.GetEffectiveDocType()) && request.GetEffectiveDocumentId() is > 0)
        {
            lookupType = request.GetEffectiveDocType();
            lookupId = request.GetEffectiveDocumentId();
        }

        if (lookupType is not null && lookupId is > 0 && docTypeRegistry.TryGet(lookupType, out _))
        {
            var doc = await documentCommands.GetByIdAsync(lookupType, lookupId.Value, ct);
            if (doc is not null)
            {
                var line = request.LineId is > 0
                    ? doc.Lines.FirstOrDefault(l => l.Id == request.LineId.Value && badMatIds.Contains(l.MaterialId))
                    : null;
                line ??= doc.Lines.FirstOrDefault(l => badMatIds.Contains(l.MaterialId));

                if (line is not null && badMatMap.TryGetValue(line.MaterialId, out var matchedMat))
                {
                    var rowNo = line.Sort > 0 ? line.Sort : doc.Lines.IndexOf(line) + 1;
                    return $"第 {rowNo} 行物料「{matchedMat.Code} {matchedMat.Name}」为需检物料，不允许走暂收入库，请先完成来料检验(IQC)";
                }
            }
        }

        var firstBad = badMats[0];
        return $"物料「{firstBad.Code} {firstBad.Name}」为需检物料，不允许走暂收入库，请先完成来料检验(IQC)";
    }

    private async Task<Dictionary<long, decimal>> ComputePurchaseLineRemainingMapAsync(
        string docType,
        IReadOnlyList<long> lineIds,
        long tenantId,
        CancellationToken ct)
    {
        var map = new Dictionary<long, decimal>();
        if (lineIds.Count == 0)
        {
            return map;
        }

        var distinctIds = lineIds.Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            return map;
        }

        var normalized = docType.Trim().ToLowerInvariant();
        switch (normalized)
        {
            case PurchaseDocTypes.Iqc:
            {
                var iqcLines = await db.Queryable<WmsPurIqcLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && distinctIds.Contains(l.Id))
                    .ToListAsync(ct);

                foreach (var line in iqcLines)
                {
                    var pullRem = await PurchaseGateHelper.ComputeIqcLinePullRemainingAsync(
                        db, tenantId, line.Id, ct);
                    map[line.Id] = pullRem ?? Math.Max(0m, line.QualifiedQty - line.ExecutedQty);
                }
                break;
            }

            case PurchaseDocTypes.Receive:
            {
                var receiveLines = await db.Queryable<WmsPurReceiveLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && distinctIds.Contains(l.Id))
                    .ToListAsync(ct);

                foreach (var line in receiveLines)
                {
                    map[line.Id] = await PurchaseGateHelper.ComputeReceiveLinePoolRemainingAsync(
                        db, tenantId, line, string.Empty, 0L, ct);
                }
                break;
            }

            case PurchaseDocTypes.Order:
            {
                var orderLines = await db.Queryable<WmsPurOrderLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && distinctIds.Contains(l.Id))
                    .ToListAsync(ct);

                foreach (var line in orderLines)
                {
                    var pullRem = await PurchaseGateHelper.ComputeOrderLinePullRemainingAsync(
                        db, tenantId, line.Id, ct);
                    map[line.Id] = pullRem ?? Math.Max(0m, line.Qty - line.ExecutedQty);
                }
                break;
            }

            case PurchaseDocTypes.Delivery:
            {
                var delLines = await db.Queryable<WmsPurDeliveryLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && distinctIds.Contains(l.Id))
                    .ToListAsync(ct);

                foreach (var line in delLines)
                {
                    var pullRem = await PurchaseGateHelper.ComputeDeliveryLinePullRemainingAsync(
                        db, tenantId, line.Id, ct);
                    map[line.Id] = pullRem ?? Math.Max(0m, line.Qty - line.ExecutedQty);
                }
                break;
            }
        }

        return map;
    }

    private static PdaScanCheckResultDto BuildInvalidScan(
        ScanResolveResultDto resolved,
        string errorCode,
        string reason)
        => new()
        {
            Valid = false,
            ErrorCode = errorCode,
            Reason = reason,
            Guidance = ResolveErrorGuidance(errorCode),
            Matched = resolved.Matched,
            RawValue = resolved.RawValue,
            Kind = resolved.Kind,
            Barcode = resolved.Barcode,
            Container = resolved.Container,
            ExpandedBarcodes = resolved.ExpandedBarcodes,
            Material = resolved.Material,
            Warehouse = resolved.Warehouse,
            Location = resolved.Location,
            Document = resolved.Document
        };

    private async Task<List<PdaTodoDocDto>> LoadOwnTodoDocumentsAsync(
        DocTypeDefinition def,
        long tenantId,
        bool includeDrafts,
        CancellationToken ct)
    {
        var headerTable = def.Tables.HeaderTable;
        var lineTable = def.Tables.LineTable;
        if (!SafeSqlIdentRegex().IsMatch(headerTable)
            || !SafeSqlIdentRegex().IsMatch(lineTable)
            || !db.DbMaintenance.IsAnyTable(headerTable, false)
            || !db.DbMaintenance.IsAnyTable(lineTable, false))
        {
            return [];
        }

        var isStocktakeDiff = string.Equals(def.Code, StocktakeDocTypes.Diff, StringComparison.OrdinalIgnoreCase);
        var statusFilter = isStocktakeDiff
            ? $"\"doc_status\" IN ({DocStatuses.Draft}, {DocStatuses.Confirmed})"
            : includeDrafts
                ? $"\"doc_status\" IN ({DocStatuses.Draft}, {DocStatuses.Confirmed}, {DocStatuses.Audited})"
                : $"\"doc_status\" = {DocStatuses.Audited}";

        var isStocktakePlan = string.Equals(def.Code, StocktakeDocTypes.Plan, StringComparison.OrdinalIgnoreCase);
        var hasDiffDocCol = isStocktakePlan && db.DbMaintenance.GetColumnInfosByTableName(headerTable, false)
            .Any(c => string.Equals(c.DbColumnName, "diff_doc_id", StringComparison.OrdinalIgnoreCase));
        var extraFilter = " AND \"progress\" != @completed";

        var sqlParams = new List<SugarParameter>
        {
            new("@tenantId", tenantId),
            new("@completed", DocProgresses.Completed)
        };

        var whScopeSql = string.Empty;
        if (TryGetRestrictedWarehouses(out var allowedWhIds))
        {
            var colInfos = db.DbMaintenance.GetColumnInfosByTableName(headerTable, false);
            var hasWhCol = colInfos.Any(c => string.Equals(c.DbColumnName, "warehouse_id", StringComparison.OrdinalIgnoreCase));
            var hasToWhCol = colInfos.Any(c => string.Equals(c.DbColumnName, "to_warehouse_id", StringComparison.OrdinalIgnoreCase));
            if (hasWhCol || hasToWhCol)
            {
                if (allowedWhIds.Count == 0)
                {
                    return [];
                }
                var whParams = new List<string>(allowedWhIds.Count);
                for (var wi = 0; wi < allowedWhIds.Count; wi++)
                {
                    var wp = $"@pda_wh_{wi}";
                    whParams.Add(wp);
                    sqlParams.Add(new SugarParameter(wp, allowedWhIds[wi]));
                }
                var inClause = string.Join(", ", whParams);
                whScopeSql = hasWhCol && hasToWhCol
                    ? $" AND (\"warehouse_id\" IN ({inClause}) OR \"to_warehouse_id\" IN ({inClause}))"
                    : hasWhCol
                        ? $" AND \"warehouse_id\" IN ({inClause})"
                        : $" AND \"to_warehouse_id\" IN ({inClause})";
            }
        }

        var hdrDt = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM \"{headerTable}\" WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND {statusFilter}{extraFilter}{whScopeSql} ORDER BY \"id\" DESC LIMIT 100",
            sqlParams.ToArray());

        if (hdrDt.Rows.Count == 0)
        {
            return [];
        }

        var headerIds = new List<long>(hdrDt.Rows.Count);
        foreach (DataRow r in hdrDt.Rows)
        {
            headerIds.Add(Convert.ToInt64(r["id"], CultureInfo.InvariantCulture));
        }

        var idParams = new List<SugarParameter> { new("@tenantId", tenantId) };
        var idPlaceholders = new List<string>(headerIds.Count);
        for (var i = 0; i < headerIds.Count; i++)
        {
            var p = $"@hid_{i}";
            idPlaceholders.Add(p);
            idParams.Add(new SugarParameter(p, headerIds[i]));
        }

        var lineDt = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM \"{lineTable}\" WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"header_id\" IN ({string.Join(", ", idPlaceholders)}) ORDER BY \"sort\" ASC, \"id\" ASC",
            idParams.ToArray());

        var linesByHeader = new Dictionary<long, List<DataRow>>();
        var matIds = new HashSet<long>();
        var uomIds = new HashSet<long>();
        var whIds = new HashSet<long>();
        var locIds = new HashSet<long>();
        var partnerIds = new HashSet<long>();

        foreach (DataRow hr in hdrDt.Rows)
        {
            var pid = ReadNullableLong(hr, "partner_id");
            if (pid is > 0) partnerIds.Add(pid.Value);
            var whId = ReadNullableLong(hr, "warehouse_id");
            if (whId is > 0) whIds.Add(whId.Value);
            var toWhId = ReadNullableLong(hr, "to_warehouse_id");
            if (toWhId is > 0) whIds.Add(toWhId.Value);
        }

        foreach (DataRow lr in lineDt.Rows)
        {
            var hid = Convert.ToInt64(lr["header_id"], CultureInfo.InvariantCulture);
            if (!linesByHeader.TryGetValue(hid, out var list))
            {
                list = [];
                linesByHeader[hid] = list;
            }
            list.Add(lr);

            var mid = ReadNullableLong(lr, "material_id");
            if (mid is > 0) matIds.Add(mid.Value);
            var uid = ReadNullableLong(lr, "uom_id");
            if (uid is > 0) uomIds.Add(uid.Value);
            var w = ReadNullableLong(lr, "warehouse_id");
            if (w is > 0) whIds.Add(w.Value);
            var tw = ReadNullableLong(lr, "to_warehouse_id");
            if (tw is > 0) whIds.Add(tw.Value);
            var l = ReadNullableLong(lr, "location_id");
            if (l is > 0) locIds.Add(l.Value);
            var tl = ReadNullableLong(lr, "to_location_id");
            if (tl is > 0) locIds.Add(tl.Value);
        }

        var (matMap, uomMap, whMap, locMap, partnerMap) = await LoadLookupMapsAsync(matIds, uomIds, whIds, locIds, partnerIds, ct);

        var isPurchaseSourceDocType = string.Equals(def.Code, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase)
            || string.Equals(def.Code, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
            || string.Equals(def.Code, PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase)
            || string.Equals(def.Code, PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase);

        var purchaseRealRemainingMap = new Dictionary<long, decimal>();
        if (isPurchaseSourceDocType)
        {
            var auditedLineIds = new List<long>();
            foreach (DataRow hr in hdrDt.Rows)
            {
                if (ReadInt(hr, "doc_status") != DocStatuses.Audited)
                {
                    continue;
                }
                var hid = Convert.ToInt64(hr["id"], CultureInfo.InvariantCulture);
                if (linesByHeader.TryGetValue(hid, out var found))
                {
                    foreach (var lr in found)
                    {
                        auditedLineIds.Add(Convert.ToInt64(lr["id"], CultureInfo.InvariantCulture));
                    }
                }
            }

            if (auditedLineIds.Count > 0)
            {
                purchaseRealRemainingMap = await ComputePurchaseLineRemainingMapAsync(def.Code, auditedLineIds, tenantId, ct);
            }
        }

        var diffHeaderMap = new Dictionary<long, (long Id, string DocNo, int DocStatus)>();
        if (isStocktakePlan && hasDiffDocCol && db.DbMaintenance.IsAnyTable(StocktakeTables.DiffHeader, false))
        {
            var diffIds = new List<long>();
            foreach (DataRow hr in hdrDt.Rows)
            {
                var did = ReadNullableLong(hr, "diff_doc_id");
                if (did is > 0)
                {
                    diffIds.Add(did.Value);
                }
            }

            if (diffIds.Count > 0)
            {
                var distinctDiffIds = diffIds.Distinct().ToList();
                var diffHeaders = await db.Queryable<WmsStkDiffHeader>()
                    .Where(d => d.TenantId == tenantId && !d.IsDeleted && distinctDiffIds.Contains(d.Id))
                    .Select(d => new { d.Id, d.DocNo, d.DocStatus })
                    .ToListAsync(ct);

                foreach (var dh in diffHeaders)
                {
                    diffHeaderMap[dh.Id] = (dh.Id, dh.DocNo, dh.DocStatus);
                }
            }
        }

        var result = new List<PdaTodoDocDto>(hdrDt.Rows.Count);
        foreach (DataRow hr in hdrDt.Rows)
        {
            var id = Convert.ToInt64(hr["id"], CultureInfo.InvariantCulture);
            var docStatus = ReadInt(hr, "doc_status");
            var progress = ReadInt(hr, "progress");
            var hdrWh = ReadNullableLong(hr, "warehouse_id");
            var hdrToWh = ReadNullableLong(hr, "to_warehouse_id");
            var hdrPartner = ReadNullableLong(hr, "partner_id");

            long? linkedDiffDocId = null;
            string? linkedDiffDocNo = null;
            int? linkedDiffDocStatus = null;
            if (isStocktakePlan && hasDiffDocCol)
            {
                var planDiffId = ReadNullableLong(hr, "diff_doc_id");
                if (progress != DocProgresses.NotStarted || planDiffId is > 0)
                {
                    if (planDiffId is not > 0
                        || !diffHeaderMap.TryGetValue(planDiffId.Value, out var diffInfo)
                        || diffInfo.DocStatus >= DocStatuses.Audited)
                    {
                        continue;
                    }

                    linkedDiffDocId = diffInfo.Id;
                    linkedDiffDocNo = diffInfo.DocNo;
                    linkedDiffDocStatus = diffInfo.DocStatus;
                }
            }

            var rawLines = linesByHeader.TryGetValue(id, out var foundLines) ? foundLines : [];
            var todoLines = new List<PdaTodoLineDto>(rawLines.Count);
            foreach (var lr in rawLines)
            {
                var lineId = Convert.ToInt64(lr["id"], CultureInfo.InvariantCulture);
                var matId = ReadNullableLong(lr, "material_id") ?? 0;
                var uomId = ReadNullableLong(lr, "uom_id");
                var whId = ReadNullableLong(lr, "warehouse_id") ?? hdrWh;
                var toWhId = ReadNullableLong(lr, "to_warehouse_id") ?? hdrToWh;
                var locId = ReadNullableLong(lr, "location_id");
                var toLocId = ReadNullableLong(lr, "to_location_id");
                var qty = ReadDecimal(lr, "qty");
                var execQty = ReadDecimal(lr, "executed_qty");
                var lineRemaining = docStatus == DocStatuses.Audited && purchaseRealRemainingMap.TryGetValue(lineId, out var realRem)
                    ? realRem
                    : docStatus == DocStatuses.Audited && string.Equals(def.Code, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase)
                        ? Math.Max(0m, ReadDecimal(lr, "qualified_qty") - execQty)
                        : Math.Max(0m, qty - execQty);

                matMap.TryGetValue(matId, out var mat);
                var effUomId = uomId ?? mat?.StockUomId;

                todoLines.Add(new PdaTodoLineDto
                {
                    Id = lineId,
                    SourceLineId = ReadNullableLong(lr, "source_line_id"),
                    Sort = ReadInt(lr, "sort"),
                    MaterialId = matId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    MaterialSpec = mat?.Spec,
                    ControlType = mat?.ControlType,
                    UomId = effUomId,
                    UomName = effUomId.HasValue && uomMap.TryGetValue(effUomId.Value, out var uom) ? uom.Name : null,
                    Qty = qty,
                    ExecutedQty = execQty,
                    RemainingQty = lineRemaining,
                    WarehouseId = whId,
                    WarehouseName = whId.HasValue && whMap.TryGetValue(whId.Value, out var w) ? w.Name : null,
                    LocationId = locId,
                    LocationName = locId.HasValue && locMap.TryGetValue(locId.Value, out var loc) ? loc.Name : null,
                    ToWarehouseId = toWhId,
                    ToWarehouseName = toWhId.HasValue && whMap.TryGetValue(toWhId.Value, out var tw) ? tw.Name : null,
                    ToLocationId = toLocId,
                    ToLocationName = toLocId.HasValue && locMap.TryGetValue(toLocId.Value, out var tloc) ? tloc.Name : null,
                    LotNo = ReadString(lr, "lot_no"),
                    BookQty = ReadNullableDecimal(lr, "book_qty"),
                    FirstCountQty = ReadNullableDecimal(lr, "first_count_qty"),
                    RecountQty = ReadNullableDecimal(lr, "recount_qty")
                });
            }

            var totalRemaining = todoLines.Sum(l => l.RemainingQty);
            if (docStatus == DocStatuses.Audited && isPurchaseSourceDocType && todoLines.Count > 0 && totalRemaining <= 0m)
            {
                continue;
            }

            var sourceDocNo = ReadString(hr, "source_doc_no");
            if (string.IsNullOrWhiteSpace(sourceDocNo) && isStocktakeDiff)
            {
                sourceDocNo = ReadString(hr, "stocktake_no");
            }

            result.Add(new PdaTodoDocDto
            {
                Id = id,
                DocNo = ReadString(hr, "doc_no") ?? string.Empty,
                DocType = def.Code,
                DocTypeName = def.Name,
                DocStatus = docStatus,
                Progress = progress,
                TodoKind = docStatus == DocStatuses.Audited ? "pending_execute" : "pending_submit",
                PartnerId = hdrPartner,
                PartnerName = hdrPartner.HasValue && partnerMap.TryGetValue(hdrPartner.Value, out var p) ? p.Name : null,
                WarehouseId = hdrWh,
                WarehouseName = hdrWh.HasValue && whMap.TryGetValue(hdrWh.Value, out var wh) ? wh.Name : null,
                ToWarehouseId = hdrToWh,
                ToWarehouseName = hdrToWh.HasValue && whMap.TryGetValue(hdrToWh.Value, out var twh) ? twh.Name : null,
                SourceDocNo = sourceDocNo,
                DiffDocId = linkedDiffDocId,
                DiffDocNo = linkedDiffDocNo,
                DiffDocStatus = linkedDiffDocStatus,
                Remark = ReadString(hr, "remark"),
                TotalQty = todoLines.Sum(l => l.Qty),
                RemainingQty = totalRemaining,
                LineCount = todoLines.Count,
                CreatedAt = hr.Table.Columns.Contains("created_at") && hr["created_at"] is not null and not DBNull
                    ? Convert.ToDateTime(hr["created_at"], CultureInfo.InvariantCulture)
                    : DateTime.UtcNow,
                Lines = todoLines
            });
        }

        return result;
    }

    private async Task<List<PdaTodoDocDto>> BuildPullCandidateTodosAsync(
        IReadOnlyList<PullCandidateItemDto> candidates,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        var matIds = new HashSet<long>();
        var uomIds = new HashSet<long>();
        var whIds = new HashSet<long>();
        var locIds = new HashSet<long>();
        var partnerIds = new HashSet<long>();

        foreach (var c in candidates)
        {
            if (TryGetLong(c.SourceLine, "material_id", out var mid)) matIds.Add(mid);
            if (TryGetLong(c.SourceLine, "uom_id", out var uid)) uomIds.Add(uid);
            if (TryGetLong(c.SourceLine, "warehouse_id", out var lw) || TryGetLong(c.SourceHeader, "warehouse_id", out lw)) whIds.Add(lw);
            if (TryGetLong(c.SourceLine, "location_id", out var ll)) locIds.Add(ll);
            if (TryGetLong(c.SourceHeader, "partner_id", out var pid)) partnerIds.Add(pid);
        }

        var (matMap, uomMap, whMap, locMap, partnerMap) = await LoadLookupMapsAsync(matIds, uomIds, whIds, locIds, partnerIds, ct);

        var tenantId = ResolveTenantId();
        var realRemByPage = new Dictionary<string, Dictionary<long, decimal>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pageGroup in candidates
            .Where(c => c.SourceLineId is > 0
                && (string.Equals(c.SourcePage, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.SourcePage, PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.SourcePage, PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(c => c.SourcePage.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var srcLineIds = pageGroup.Select(c => c.SourceLineId!.Value).Distinct().ToList();
            realRemByPage[pageGroup.Key] = await ComputePurchaseLineRemainingMapAsync(pageGroup.Key, srcLineIds, tenantId, ct);
        }

        var groups = candidates.GroupBy(c => (c.SourcePage, c.SourceId));
        var list = new List<PdaTodoDocDto>();

        foreach (var grp in groups)
        {
            var first = grp.First();
            docTypeRegistry.TryGet(first.SourcePage, out var srcDef);

            TryGetLong(first.SourceHeader, "partner_id", out var hdrPartner);
            TryGetLong(first.SourceHeader, "warehouse_id", out var hdrWh);

            var lines = new List<PdaTodoLineDto>();
            var idx = 1;
            foreach (var c in grp)
            {
                var effectiveRem = c.SourceLineId is > 0
                    && realRemByPage.TryGetValue(c.SourcePage.Trim(), out var pageRemMap)
                    && pageRemMap.TryGetValue(c.SourceLineId.Value, out var computedRem)
                    ? computedRem
                    : c.EffectiveRemaining;
                if (effectiveRem <= 0m)
                {
                    continue;
                }

                TryGetLong(c.SourceLine, "material_id", out var matId);
                TryGetLong(c.SourceLine, "uom_id", out var uomId);
                var whId = TryGetLong(c.SourceLine, "warehouse_id", out var lwh) ? lwh : (hdrWh > 0 ? hdrWh : (long?)null);
                var locId = TryGetLong(c.SourceLine, "location_id", out var lloc) ? lloc : (long?)null;

                matMap.TryGetValue(matId, out var mat);
                var effUomId = uomId > 0 ? uomId : mat?.StockUomId;

                lines.Add(new PdaTodoLineDto
                {
                    Id = c.SourceLineId ?? 0,
                    SourceLineId = c.SourceLineId,
                    Sort = idx++,
                    MaterialId = matId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    MaterialSpec = mat?.Spec,
                    ControlType = mat?.ControlType,
                    UomId = effUomId,
                    UomName = effUomId.HasValue && uomMap.TryGetValue(effUomId.Value, out var uom) ? uom.Name : null,
                    Qty = effectiveRem,
                    ExecutedQty = 0m,
                    RemainingQty = effectiveRem,
                    WarehouseId = whId,
                    WarehouseName = whId.HasValue && whMap.TryGetValue(whId.Value, out var wh) ? wh.Name : null,
                    LocationId = locId,
                    LocationName = locId.HasValue && locMap.TryGetValue(locId.Value, out var loc) ? loc.Name : null,
                    LotNo = c.SourceLine.TryGetValue("lot_no", out var ln) ? Convert.ToString(ln, CultureInfo.InvariantCulture) : null
                });
            }

            if (lines.Count == 0 || lines.Sum(l => l.RemainingQty) <= 0m)
            {
                continue;
            }

            list.Add(new PdaTodoDocDto
            {
                Id = grp.Key.SourceId,
                DocNo = first.SourceDocNo,
                DocType = first.SourcePage,
                DocTypeName = srcDef?.Name ?? first.SourcePage,
                DocStatus = first.DocStatus,
                Progress = DocProgresses.NotStarted,
                TodoKind = "pull_candidate",
                SourcePage = first.SourcePage,
                PartnerId = hdrPartner > 0 ? hdrPartner : null,
                PartnerName = hdrPartner > 0 && partnerMap.TryGetValue(hdrPartner, out var p) ? p.Name : null,
                WarehouseId = hdrWh > 0 ? hdrWh : null,
                WarehouseName = hdrWh > 0 && whMap.TryGetValue(hdrWh, out var w) ? w.Name : null,
                TotalQty = lines.Sum(l => l.RemainingQty),
                RemainingQty = lines.Sum(l => l.RemainingQty),
                LineCount = lines.Count,
                CreatedAt = DateTime.UtcNow,
                Lines = lines
            });
        }

        return list;
    }

    private async Task<(
        Dictionary<long, MdMaterial> Materials,
        Dictionary<long, MdUom> Uoms,
        Dictionary<long, MdWarehouse> Warehouses,
        Dictionary<long, MdLocation> Locations,
        Dictionary<long, MdPartner> Partners)> LoadLookupMapsAsync(
        HashSet<long> matIds,
        HashSet<long> uomIds,
        HashSet<long> whIds,
        HashSet<long> locIds,
        HashSet<long> partnerIds,
        CancellationToken ct)
    {
        var matMap = matIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        foreach (var m in matMap.Values)
        {
            if (m.StockUomId > 0)
            {
                uomIds.Add(m.StockUomId);
            }
        }

        var uomMap = uomIds.Count == 0
            ? []
            : (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).ToListAsync(ct))
                .ToDictionary(u => u.Id);

        var whMap = whIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var locMap = locIds.Count == 0
            ? []
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        var partnerMap = partnerIds.Count == 0
            ? []
            : (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id)).ToListAsync(ct))
                .ToDictionary(p => p.Id);

        return (matMap, uomMap, whMap, locMap, partnerMap);
    }

    private static DocumentAggregate BuildAggregateFromSubmitRequest(string docType, PdaDocumentSubmitRequest request)
    {
        var doc = new DocumentAggregate
        {
            Id = request.Id ?? 0,
            DocNo = request.DocNo?.Trim() ?? string.Empty,
            DocType = docType,
            NoSource = request.NoSource,
            PartnerId = request.PartnerId,
            WarehouseId = request.WarehouseId,
            ToWarehouseId = request.ToWarehouseId,
            SourceDocNo = request.SourceDocNo?.Trim(),
            Remark = request.Remark?.Trim(),
            AutoAudit = request.AutoAudit
        };

        if (request.ExtraFields is not null)
        {
            foreach (var (k, v) in request.ExtraFields)
            {
                if (!string.IsNullOrWhiteSpace(k))
                {
                    doc.ExtraFields[k.Trim()] = UnwrapJsonValue(v);
                }
            }
        }

        var reqLines = request.Lines ?? [];
        var reqBarcodes = request.Barcodes ?? [];

        var linesBySort = new Dictionary<int, long>();
        for (var i = 0; i < reqLines.Count; i++)
        {
            var reqLine = reqLines[i];
            var sort = reqLine.Sort is > 0 ? reqLine.Sort.Value : i + 1;
            var lineId = reqLine.Id is > 0 ? reqLine.Id.Value : SnowFlakeSingle.Instance.NextId();

            var line = new DocumentLine
            {
                Id = lineId,
                Sort = sort,
                MaterialId = reqLine.MaterialId,
                UomId = reqLine.UomId,
                Qty = reqLine.Qty,
                WarehouseId = reqLine.WarehouseId ?? request.WarehouseId,
                LocationId = reqLine.LocationId,
                ToWarehouseId = reqLine.ToWarehouseId ?? request.ToWarehouseId,
                ToLocationId = reqLine.ToLocationId,
                LotNo = string.IsNullOrWhiteSpace(reqLine.LotNo) ? null : reqLine.LotNo.Trim(),
                SourcePage = string.IsNullOrWhiteSpace(reqLine.SourcePage) ? null : reqLine.SourcePage.Trim(),
                SourceId = reqLine.SourceId,
                SourceLineId = reqLine.SourceLineId,
                InTransitId = reqLine.InTransitId,
                Remark = string.IsNullOrWhiteSpace(reqLine.Remark) ? null : reqLine.Remark.Trim()
            };

            if (reqLine.ExtraFields is not null)
            {
                foreach (var (k, v) in reqLine.ExtraFields)
                {
                    if (!string.IsNullOrWhiteSpace(k))
                    {
                        line.ExtraFields[k.Trim()] = UnwrapJsonValue(v);
                    }
                }
            }

            doc.Lines.Add(line);
            linesBySort.TryAdd(sort, lineId);
        }

        for (var i = 0; i < reqBarcodes.Count; i++)
        {
            var reqBc = reqBarcodes[i];
            var targetLineId = reqBc.LineId;
            if (targetLineId is not > 0 && reqBc.LineSort is > 0 && linesBySort.TryGetValue(reqBc.LineSort.Value, out var mappedId))
            {
                targetLineId = mappedId;
            }
            else if (targetLineId is not > 0 && doc.Lines.Count == 1)
            {
                targetLineId = doc.Lines[0].Id;
            }

            doc.Barcodes.Add(new DocumentBarcodeRecord
            {
                Id = reqBc.Id is > 0 ? reqBc.Id.Value : SnowFlakeSingle.Instance.NextId(),
                LineId = targetLineId,
                Sort = i + 1,
                BarcodeId = reqBc.BarcodeId,
                BarcodeCode = reqBc.BarcodeCode?.Trim() ?? string.Empty,
                ContainerId = reqBc.ContainerId,
                ContainerCode = string.IsNullOrWhiteSpace(reqBc.ContainerCode) ? null : reqBc.ContainerCode.Trim(),
                MaterialId = reqBc.MaterialId,
                LotNo = string.IsNullOrWhiteSpace(reqBc.LotNo) ? null : reqBc.LotNo.Trim(),
                Qty = reqBc.Qty,
                WarehouseId = reqBc.WarehouseId ?? request.WarehouseId,
                LocationId = reqBc.LocationId,
                Remark = string.IsNullOrWhiteSpace(reqBc.Remark) ? null : reqBc.Remark.Trim()
            });
        }

        return doc;
    }

    private static object? UnwrapJsonValue(object? val)
    {
        if (val is not JsonElement el)
        {
            return val;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDecimal(),
            _ => el.GetRawText()
        };
    }

    /// <summary>暂收审核会生成来料检验单，把检验单号带回 PDA，便于「去检验」直接选中。</summary>
    private async Task AttachGeneratedIqcAsync(DocumentCommandResult result, CancellationToken ct)
    {
        long? iqcId = null;
        foreach (var line in result.Document.Lines)
        {
            if (line.ExtraFields is null || !line.ExtraFields.TryGetValue("iqc_id", out var raw) || raw is null)
            {
                continue;
            }

            long parsed = 0;
            switch (raw)
            {
                case long l:
                    parsed = l;
                    break;
                case int i:
                    parsed = i;
                    break;
                case JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n):
                    parsed = n;
                    break;
                default:
                    long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed);
                    break;
            }

            if (parsed > 0)
            {
                iqcId = parsed;
                break;
            }
        }

        if (iqcId is not > 0)
        {
            return;
        }

        var iqcNo = await db.Queryable<WmsPurIqcHeader>()
            .Where(h => h.Id == iqcId.Value && !h.IsDeleted)
            .Select(h => h.DocNo)
            .FirstAsync(ct);
        if (string.IsNullOrWhiteSpace(iqcNo))
        {
            return;
        }

        result.RelatedDocType = PurchaseDocTypes.Iqc;
        result.RelatedDocNo = iqcNo;
    }

    private (long TenantId, long UserId) RequireActor()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        }

        return (ResolveTenantId(), currentUser.UserId.Value);
    }

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    private async Task EnsurePermissionAsync(string permissionCode, CancellationToken ct)
    {
        if (!await HasPermissionAsync(permissionCode, ct))
        {
            throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private async Task EnsureAnyDocumentPermissionAsync(string docType, IReadOnlyList<string> actions, CancellationToken ct)
        => await EnsureAnyPermissionsAsync(actions.Select(act => $"lc:{docType}:{act}").ToList(), ct);

    private async Task EnsureAnyPermissionsAsync(IReadOnlyList<string> permissions, CancellationToken ct)
    {
        RequireActor();
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
        {
            return;
        }

        var tenantId = ResolveTenantId();
        var perms = await permissionProvider.GetPermissionsAsync(currentUser.UserId!.Value, tenantId, ct);
        foreach (var perm in permissions)
        {
            if (perms.Contains(perm))
            {
                return;
            }
        }

        throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
    }

    private async Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct)
    {
        RequireActor();
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
        {
            return true;
        }

        var tenantId = ResolveTenantId();
        var perms = await permissionProvider.GetPermissionsAsync(currentUser.UserId!.Value, tenantId, ct);
        return perms.Contains(permissionCode);
    }

    private static DocAction ParseDocAction(string action)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            throw new BizException("单据动作不能为空", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        return action.Trim().ToLowerInvariant() switch
        {
            "confirm" => DocAction.Confirm,
            "unconfirm" => DocAction.Unconfirm,
            "audit" => DocAction.Audit,
            "unaudit" => DocAction.Unaudit,
            "reject" => DocAction.Reject,
            "execute" => DocAction.Execute,
            "unexecute" => DocAction.Unexecute,
            "revokeline" or "revoke_line" => DocAction.RevokeLine,
            "close" => DocAction.Close,
            "reopen" => DocAction.Reopen,
            _ => throw new BizException($"不支持的单据动作 '{action}'", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest)
        };
    }

    private static string MapActionToPermission(DocTypeDefinition def, DocAction action)
    {
        if (def.States.TryGetRule(action, out var rule)
            && !string.IsNullOrWhiteSpace(rule.PermissionSuffix))
        {
            return rule.PermissionSuffix.Trim().ToLowerInvariant();
        }

        return action switch
        {
            DocAction.Confirm or DocAction.Audit or DocAction.Reject or DocAction.Close or DocAction.Reopen => PermissionActions.Audit,
            DocAction.Unconfirm or DocAction.Unaudit or DocAction.RevokeLine => PermissionActions.Unaudit,
            DocAction.Delete => PermissionActions.Delete,
            DocAction.Save => PermissionActions.Update,
            _ => PermissionActions.Other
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

    private static bool TryGetLong(Dictionary<string, object?> dict, string key, out long value)
    {
        if (dict.TryGetValue(key, out var raw) && raw is not null)
        {
            if (raw is long l && l > 0)
            {
                value = l;
                return true;
            }
            if (raw is int i && i > 0)
            {
                value = i;
                return true;
            }
            if (long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                && parsed > 0)
            {
                value = parsed;
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static int ReadInt(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToInt32(row[col], CultureInfo.InvariantCulture)
            : 0;

    private static long? ReadNullableLong(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToInt64(row[col], CultureInfo.InvariantCulture)
            : null;

    private static decimal ReadDecimal(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToDecimal(row[col], CultureInfo.InvariantCulture)
            : 0m;

    private static decimal? ReadNullableDecimal(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToDecimal(row[col], CultureInfo.InvariantCulture)
            : null;

    private sealed record GeneratedUnitBarcodeTracking(
        long BarcodeId,
        long? BatchId,
        int LineIndex,
        DateTime? ExplicitExpireDate,
        bool HasUpstreamSource);

    private static bool IsInboundReceivingDocType(DocTypeDefinition def)
        => def.Execution.Values.Any(e => e.PostingMode is DocPostingMode.StockInbound or DocPostingMode.BarcodeOnly)
           || string.Equals(def.Code, "sal_return", StringComparison.OrdinalIgnoreCase);

    private async Task<List<GeneratedUnitBarcodeTracking>> PrepareAndValidateUnitBarcodesForSubmitAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        PdaDocumentSubmitRequest request,
        CancellationToken ct)
    {
        var isInbound = IsInboundReceivingDocType(def);
        var anyAutoGenRequested = request.AutoGenerateUnitBarcodes
                                  || (request.Lines?.Any(l => l.AutoGenerateUnitBarcodes) ?? false);

        if (!isInbound)
        {
            if (anyAutoGenRequested)
            {
                throw new BizException(
                    "仅收货/入库类单据支持单品物料手填数量自动生成单品码",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
            return [];
        }

        var matIds = doc.Lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        if (matIds.Count == 0)
        {
            return [];
        }

        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var reqLines = request.Lines ?? [];
        var trackings = new List<GeneratedUnitBarcodeTracking>();

        for (var i = 0; i < doc.Lines.Count && i < reqLines.Count; i++)
        {
            var line = doc.Lines[i];
            var reqLine = reqLines[i];

            if (!matMap.TryGetValue(line.MaterialId, out var mat))
            {
                continue;
            }

            if (!string.Equals(MaterialControlTypes.Normalize(mat.ControlType), MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var existingLineBarcodes = doc.Barcodes
                .Where(b => !b.IsReversed && b.LineId == line.Id)
                .ToList();
            var scannedQty = existingLineBarcodes.Sum(b => b.Qty > 0m ? b.Qty : 1m);
            var autoGen = reqLine.AutoGenerateUnitBarcodes || request.AutoGenerateUnitBarcodes;

            if (existingLineBarcodes.Count == 0 && !autoGen)
            {
                throw new BizException(
                    $"第 {i + 1} 行物料「{mat.Code} - {mat.Name}」为单品管控，禁止无码直接入账；请扫描单品码或使用手填数量自动生成单品码",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            if (!autoGen)
            {
                continue;
            }

            var toGenerateQty = line.Qty - scannedQty;
            if (existingLineBarcodes.Count > 0 && toGenerateQty == 0m)
            {
                continue;
            }

            if (toGenerateQty <= 0m || decimal.Truncate(toGenerateQty) != toGenerateQty)
            {
                throw new BizException(
                    $"第 {i + 1} 行单品管控物料「{mat.Code}」手填生成数量必须为正整数",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            if (toGenerateQty > MaxManualUnitGenerateQty)
            {
                throw new BizException(
                    $"第 {i + 1} 行单品管控物料单次自动生成单品码数量不能超过 {MaxManualUnitGenerateQty} 个",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            var produceDate = reqLine.ProduceDate ?? TryReadDateTime(line.ExtraFields, "produce_date", "produceDate");
            var explicitExpireDate = reqLine.ExpireDate ?? TryReadDateTime(line.ExtraFields, "expire_date", "expireDate");
            var hasUpstreamSource = !string.IsNullOrWhiteSpace(line.SourcePage) && line.SourceId is > 0;

            var genResult = await barcodeGeneration.GenerateOrPreviewAsync(
                new BarcodeGenerateRequest
                {
                    PreviewOnly = false,
                    Kind = BarcodeKinds.Unit,
                    MaterialId = mat.Id,
                    LotNo = line.LotNo,
                    TotalQty = toGenerateQty,
                    PerPackQty = 1m,
                    ProduceDate = produceDate,
                    SourcePage = hasUpstreamSource ? line.SourcePage : def.Code,
                    SourceId = hasUpstreamSource ? line.SourceId : null,
                    SourceLineId = hasUpstreamSource ? line.SourceLineId : null,
                    Remark = $"PDA{def.Name}手填数量自动生码"
                },
                ct);

            foreach (var bc in genResult.Barcodes)
            {
                doc.Barcodes.Add(new DocumentBarcodeRecord
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    LineId = line.Id,
                    Sort = doc.Barcodes.Count + 1,
                    BarcodeId = bc.Id,
                    BarcodeCode = bc.Code,
                    MaterialId = mat.Id,
                    LotNo = bc.LotNo ?? line.LotNo,
                    Qty = 1m,
                    WarehouseId = line.WarehouseId ?? doc.WarehouseId,
                    LocationId = line.LocationId,
                    Remark = "PDA手填单品自动生码"
                });

                trackings.Add(new GeneratedUnitBarcodeTracking(
                    bc.Id,
                    genResult.Batch?.Id ?? bc.GenerateBatchId,
                    i,
                    explicitExpireDate,
                    hasUpstreamSource));
            }
        }

        return trackings;
    }

    private async Task EnsureUnitBarcodesBoundForInboundDocumentAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        CancellationToken ct)
    {
        if (!IsInboundReceivingDocType(def) || doc.Lines.Count == 0)
        {
            return;
        }

        var matIds = doc.Lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        if (matIds.Count == 0)
        {
            return;
        }

        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (!matMap.TryGetValue(line.MaterialId, out var mat))
            {
                continue;
            }

            if (!string.Equals(MaterialControlTypes.Normalize(mat.ControlType), MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            if (lineBarcodes.Count == 0)
            {
                throw new BizException(
                    $"第 {i + 1} 行物料「{mat.Code} - {mat.Name}」为单品管控，禁止无码直接入账；请先绑定单品码",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }
    }

    private async Task FinalizeGeneratedUnitBarcodeTraceabilityAsync(
        DocTypeDefinition def,
        DocumentAggregate savedDoc,
        List<GeneratedUnitBarcodeTracking> trackings,
        CancellationToken ct)
    {
        var noSourceTrackings = trackings.Where(t => !t.HasUpstreamSource).ToList();
        if (noSourceTrackings.Count > 0)
        {
            var batchIdsByLine = noSourceTrackings
                .Where(t => t.BatchId is > 0)
                .GroupBy(t => t.LineIndex)
                .ToDictionary(g => g.Key, g => g.Select(x => x.BatchId!.Value).Distinct().ToList());

            foreach (var grp in noSourceTrackings.GroupBy(t => t.LineIndex))
            {
                var savedLineId = grp.Key >= 0 && grp.Key < savedDoc.Lines.Count
                    ? savedDoc.Lines[grp.Key].Id
                    : (long?)null;
                var bcIds = grp.Select(x => x.BarcodeId).ToList();

                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode
                    {
                        SourcePage = def.Code,
                        SourceId = savedDoc.Id,
                        SourceLineId = savedLineId
                    })
                    .Where(b => bcIds.Contains(b.Id))
                    .ExecuteCommandAsync(ct);

                await db.Updateable<BcBarcodeLog>()
                    .SetColumns(l => new BcBarcodeLog
                    {
                        DocPage = def.Code,
                        DocId = savedDoc.Id,
                        DocNo = savedDoc.DocNo
                    })
                    .Where(l => bcIds.Contains(l.BarcodeId) && l.Action == BarcodeActions.Generate && l.DocId == null)
                    .ExecuteCommandAsync(ct);

                if (batchIdsByLine.TryGetValue(grp.Key, out var batchIds) && batchIds.Count > 0)
                {
                    await db.Updateable<BcGenerateBatch>()
                        .SetColumns(gb => new BcGenerateBatch
                        {
                            SourcePage = def.Code,
                            SourceId = savedDoc.Id,
                            SourceLineId = savedLineId
                        })
                        .Where(gb => batchIds.Contains(gb.Id))
                        .ExecuteCommandAsync(ct);
                }
            }
        }

        foreach (var grp in trackings.Where(t => t.ExplicitExpireDate.HasValue).GroupBy(t => t.ExplicitExpireDate!.Value))
        {
            var bcIds = grp.Select(x => x.BarcodeId).ToList();
            var exp = grp.Key;
            await db.Updateable<BcBarcode>()
                .SetColumns(b => new BcBarcode { ExpireDate = exp })
                .Where(b => bcIds.Contains(b.Id) && b.ExpireDate == null)
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task<IReadOnlyList<BcBarcodeDto>> LoadGeneratedBarcodeDtosAsync(
        IReadOnlyList<long> barcodeIds,
        CancellationToken ct)
    {
        if (barcodeIds.Count == 0)
        {
            return [];
        }

        var entities = await db.Queryable<BcBarcode>()
            .Where(b => barcodeIds.Contains(b.Id) && !b.IsDeleted)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        if (entities.Count == 0)
        {
            return [];
        }

        var matIds = entities.Where(b => b.MaterialId is > 0).Select(b => b.MaterialId!.Value).Distinct().ToHashSet();
        var uomIds = entities.Where(b => b.UomId is > 0).Select(b => b.UomId!.Value).Distinct().ToHashSet();
        var whIds = entities.Where(b => b.WarehouseId is > 0).Select(b => b.WarehouseId!.Value).Distinct().ToHashSet();
        var locIds = entities.Where(b => b.LocationId is > 0).Select(b => b.LocationId!.Value).Distinct().ToHashSet();
        var batchIds = entities.Where(b => b.GenerateBatchId is > 0).Select(b => b.GenerateBatchId!.Value).Distinct().ToList();

        var (matMap, uomMap, whMap, locMap, _) = await LoadLookupMapsAsync(matIds, uomIds, whIds, locIds, [], ct);
        var batchMap = batchIds.Count == 0
            ? []
            : (await db.Queryable<BcGenerateBatch>().Where(gb => batchIds.Contains(gb.Id)).ToListAsync(ct))
                .ToDictionary(gb => gb.Id, gb => gb.BatchNo);

        var orderMap = barcodeIds
            .Select((id, idx) => (id, idx))
            .ToDictionary(x => x.id, x => x.idx);

        return entities
            .OrderBy(b => orderMap.GetValueOrDefault(b.Id, int.MaxValue))
            .Select(b =>
            {
                MdMaterial? mat = null;
                if (b.MaterialId is > 0) matMap.TryGetValue(b.MaterialId.Value, out mat);
                MdUom? uom = null;
                if (b.UomId is > 0) uomMap.TryGetValue(b.UomId.Value, out uom);
                MdWarehouse? wh = null;
                if (b.WarehouseId is > 0) whMap.TryGetValue(b.WarehouseId.Value, out wh);
                MdLocation? loc = null;
                if (b.LocationId is > 0) locMap.TryGetValue(b.LocationId.Value, out loc);

                return new BcBarcodeDto
                {
                    Id = b.Id,
                    Code = b.Code,
                    Kind = b.Kind,
                    MaterialId = b.MaterialId,
                    MaterialCode = mat?.Code,
                    MaterialName = mat?.Name,
                    MaterialSpec = mat?.Spec,
                    LotNo = b.LotNo,
                    Qty = b.Qty,
                    UomId = b.UomId,
                    UomCode = uom?.Code,
                    UomName = uom?.Name,
                    FlowStatus = b.FlowStatus,
                    ValidStatus = b.ValidStatus,
                    QualityStatus = b.QualityStatus,
                    WarehouseId = b.WarehouseId,
                    WarehouseCode = wh?.Code,
                    WarehouseName = wh?.Name,
                    LocationId = b.LocationId,
                    LocationCode = loc?.Code,
                    LocationName = loc?.Name,
                    ContainerId = b.ContainerId,
                    ProduceDate = b.ProduceDate,
                    ExpireDate = b.ExpireDate,
                    InDate = b.InDate,
                    GenerateBatchId = b.GenerateBatchId,
                    GenerateBatchNo = b.GenerateBatchId is > 0 && batchMap.TryGetValue(b.GenerateBatchId.Value, out var bn) ? bn : null,
                    SourcePage = b.SourcePage,
                    SourceId = b.SourceId,
                    SourceLineId = b.SourceLineId,
                    PrintCount = b.PrintCount,
                    LastPrintedAt = b.LastPrintedAt,
                    CreatedAt = b.CreatedAt,
                    UpdatedAt = b.UpdatedAt
                };
            })
            .ToList();
    }

    private static DateTime? TryReadDateTime(Dictionary<string, object?> dict, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!dict.TryGetValue(key, out var raw) || raw is null)
            {
                continue;
            }
            if (raw is DateTime dt)
            {
                return dt;
            }
            var text = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(text)
                && DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static string? ReadString(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToString(row[col], CultureInfo.InvariantCulture)
            : null;
}
