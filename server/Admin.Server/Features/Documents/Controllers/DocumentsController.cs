using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Core;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SqlSugar;

namespace Admin.Server.Features.Documents.Controllers;

/// <summary>
/// 通用单据类型概要 DTO（供前端与 PDA 检查已注册单据定义）。
/// </summary>
public sealed record DocTypeSummaryDto(
    string Code,
    string Name,
    string Category,
    string AuditMode,
    string HeaderTable,
    string LineTable,
    string? BarcodeTable,
    string NumberRule,
    string? AutoAuditParam,
    bool SupportsProgress,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<QtySlotSpec> Slots,
    IReadOnlyList<GateBinding> Gates);

/// <summary>
/// 通用单据扫码请求体。
/// </summary>
public sealed class DocumentScanHttpRequest
{
    public string ScanValue { get; set; } = string.Empty;
    public long? DocumentId { get; set; }
    public DocumentAggregate? Document { get; set; }
    public long? LineId { get; set; }
}

/// <summary>
/// 通用单据动作执行请求体。
/// </summary>
public sealed class DocumentActionHttpRequest
{
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
    public int? ExpectedVersion { get; set; }
    public string? Opinion { get; set; }
    public string? Reason { get; set; }
    public long? LineId { get; set; }
    public decimal? Qty { get; set; }
    public long? AllowedStocktakeId { get; set; }
    public bool AllowFifoOverride { get; set; }
    public string? OverrideReason { get; set; }
    public long? AuthorizedByUserId { get; set; }
    public IReadOnlyDictionary<string, object?>? Payload { get; set; }
}

/// <summary>
/// 通用单据内核控制器（路由前缀 <c>/api/v1/documents</c>），供前端与 PDA 统一查询单据类型、扫码校验及执行动作。
/// </summary>
[ApiController]
[Route("api/v1/documents")]
public sealed class DocumentsController(
    ISqlSugarClient db,
    IDocTypeRegistry registry,
    IDocumentCommands documentCommands,
    ILegacyUnpostedDocumentService legacyUnpostedService,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider) : ControllerBase
{
    /// <summary>查询所有已注册 <see cref="DocTypeDefinition"/> 元数据概要（未开启 MES 的租户自动过滤 MES 单据类型）。</summary>
    [HttpGet("types")]
    public async Task<ApiResult<IReadOnlyList<DocTypeSummaryDto>>> GetTypes(CancellationToken ct = default)
    {
        var enableMes = await MesFeatureGuard.IsTenantMesEnabledAsync(db, ResolveTenantId(), ct);
        var items = registry.GetAll()
            .Where(def => enableMes || !MesFeatureGuard.IsMesDocType(def.Code))
            .Select(def => new DocTypeSummaryDto(
                Code: def.Code,
                Name: def.Name,
                Category: def.Category.ToString(),
                AuditMode: def.AuditMode.ToString(),
                HeaderTable: def.Tables.HeaderTable,
                LineTable: def.Tables.LineTable,
                BarcodeTable: def.Tables.BarcodeTable,
                NumberRule: def.NumberRule,
                AutoAuditParam: def.AutoAuditParam,
                SupportsProgress: def.SupportsProgress,
                AllowedActions: def.States.Transitions
                    .Where(kv => kv.Value.Enabled)
                    .Select(kv => kv.Key.ToString())
                    .ToList(),
                Slots: def.Slots,
                Gates: def.Gates))
            .ToList();

        return ApiResult.Ok<IReadOnlyList<DocTypeSummaryDto>>(items);
    }

    /// <summary>检测历史遗留“已审核但尚未过账”单据清单（仅管理员可用）。</summary>
    [HttpGet("legacy-unposted")]
    public async Task<ApiResult<LegacyUnpostedSummaryDto>> GetLegacyUnposted(
        [FromQuery] string? docType = null,
        CancellationToken ct = default)
    {
        EnsureAdminAccess();
        return ApiResult.Ok(await legacyUnpostedService.DetectAsync(docType, ct));
    }

    /// <summary>对历史遗留“已审核但尚未过账”单据执行幂等补过账（仅管理员可用）。</summary>
    [HttpPost("legacy-unposted/remediate")]
    [OpLog("历史未过账单据补过账", "通用单据内核")]
    public async Task<ApiResult<LegacyUnpostedRemediationResultDto>> RemediateLegacyUnposted(
        [FromBody] LegacyUnpostedRemediateRequest? request,
        CancellationToken ct = default)
    {
        EnsureAdminAccess();
        return ApiResult.Ok(await legacyUnpostedService.RemediateAsync(request, ct));
    }

    /// <summary>通用单据扫码解析与明细行匹配门禁校验。</summary>
    [HttpPost("{docType}/scan")]
    public async Task<ApiResult<DocumentScanResult>> Scan(
        string docType,
        [FromBody] DocumentScanHttpRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureDocTypeAllowedForTenantAsync(db, tenantId, docType, ct);
        var def = registry.GetRequired(docType);
        await MesFeatureGuard.EnsureDocTypeAllowedForTenantAsync(db, tenantId, def.Code, ct);
        await EnsureScanPermissionAsync(def.Code, ct);

        var result = await documentCommands.ScanAsync(new DocumentScanRequest
        {
            DocType = def.Code,
            ScanValue = request.ScanValue,
            DocumentId = request.DocumentId,
            Document = request.Document,
            LineId = request.LineId
        }, ct);

        return ApiResult.Ok(result);
    }

    /// <summary>执行通用单据动作（execute / unexecute / confirm / audit / unaudit / reject / close / reopen / revokeLine 等）。</summary>
    [HttpPost("{docType}/{id:long}/actions/{actionCode}")]
    [OpLog("执行通用单据动作", "通用单据内核")]
    public async Task<ApiResult<DocumentCommandResult>> ExecuteAction(
        string docType,
        long id,
        string actionCode,
        [FromBody] DocumentActionHttpRequest? request,
        CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureDocTypeAllowedForTenantAsync(db, tenantId, docType, ct);
        var def = registry.GetRequired(docType);
        await MesFeatureGuard.EnsureDocTypeAllowedForTenantAsync(db, tenantId, def.Code, ct);
        var docAction = ParseDocAction(actionCode);

        var mappedAction = MapActionToPermission(def, docAction);
        await EnsurePermissionAsync($"lc:{def.Code}:{mappedAction}", ct);

        var body = request ?? new DocumentActionHttpRequest();
        var idempotencyKey = string.IsNullOrWhiteSpace(body.IdempotencyKey)
            ? Request?.Headers["Idempotency-Key"].FirstOrDefault()
            : body.IdempotencyKey;

        var result = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = def.Code,
            DocumentId = id,
            Action = docAction,
            IdempotencyKey = idempotencyKey,
            BizDedupKey = body.BizDedupKey,
            ExpectedVersion = body.ExpectedVersion,
            Opinion = body.Opinion,
            Reason = body.Reason,
            LineId = body.LineId,
            Qty = body.Qty,
            AllowedStocktakeId = body.AllowedStocktakeId,
            AllowFifoOverride = body.AllowFifoOverride,
            OverrideReason = body.OverrideReason,
            AuthorizedByUserId = body.AuthorizedByUserId,
            Payload = body.Payload
        }, ct);

        if (result.Duplicated && Response is not null)
        {
            Response.Headers["X-Idempotent-Replayed"] = "true";
        }

        return ApiResult.Ok(result);
    }

    private void EnsureAdminAccess()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        }

        if (!currentUser.IsSuperAdmin && !currentUser.IsTenantAdmin)
        {
            throw new BizException("仅管理员可执行历史单据过账检测与补录", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private async Task EnsureScanPermissionAsync(string docType, CancellationToken ct)
    {
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
        {
            return;
        }

        var perms = await LoadCurrentUserPermissionsAsync(ct);
        if (perms.Contains($"lc:{docType}:{PermissionActions.Select}")
            || perms.Contains("barcode:barcode:select"))
        {
            return;
        }

        throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
    }

    private async Task EnsurePermissionAsync(string requiredPermission, CancellationToken ct)
    {
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
        {
            return;
        }

        var perms = await LoadCurrentUserPermissionsAsync(ct);
        if (!perms.Contains(requiredPermission))
        {
            throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    private async Task<IReadOnlySet<string>> LoadCurrentUserPermissionsAsync(CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        }

        var tenantId = ResolveTenantId();
        return await permissionProvider.GetPermissionsAsync(currentUser.UserId.Value, tenantId, ct);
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
}
