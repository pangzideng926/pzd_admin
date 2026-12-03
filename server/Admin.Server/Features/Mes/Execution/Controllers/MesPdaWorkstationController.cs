using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Pda.Dtos;
using Admin.Server.Features.Pda.Services;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SqlSugar;

namespace Admin.Server.Features.Mes.Execution.Controllers;

/// <summary>
/// S5 B5-03 PDA 工位作业控制器（独立路径 <c>/api/v1/pda/mes/*</c>，受 <see cref="MesFeatureGuard"/> 与 <c>Idempotency-Key</c> 保护）。
/// </summary>
[ApiController]
[Route("api/v1/pda/mes")]
public sealed class MesPdaWorkstationController(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMesReportService reportService,
    IMesBoardService boardService,
    PdaIdempotencyService idempotencyService) : ControllerBase
{
    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    [HttpGet("work-orders/scan")]
    [Permission(MesExecutionPermissions.ReportSelect)]
    public async Task<ApiResult<PdaMesScanWorkOrderDto>> ScanWorkOrder(
        [FromQuery] string code,
        [FromQuery] long? workCenterId,
        [FromQuery] int? stepSeq,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.ScanWorkOrderForPdaAsync(code, workCenterId, stepSeq, ct));

    [HttpGet("defects")]
    [Permission(MesExecutionPermissions.ReportSelect)]
    public async Task<ApiResult<IReadOnlyList<PdaMesDefectOptionDto>>> GetDefects(CancellationToken ct)
        => ApiResult.Ok(await reportService.GetPdaDefectOptionsAsync(ct));

    [HttpPost("start")]
    [Permission(MesExecutionPermissions.ReportCreate)]
    [OpLog("PDA工位开工", "PDA生产执行")]
    public async Task<ApiResult<PdaCommandResponseDto<MesReportDto>>> Start(
        [FromBody] StartOperationRequest request,
        CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);
        var key = idempotencyService.RequireIdempotencyKey(Request);

        var res = await ExecuteIdempotentWithoutNestedSqliteTxAsync(
            tenantId,
            pageCode: "mes_workstation",
            commandName: "start",
            idempotencyKey: key,
            action: () =>
            {
                request.IdempotencyKey = key;
                return reportService.StartOperationAsync(request, ct);
            },
            ct: ct);

        return ApiResult.Ok(res);
    }

    [HttpPost("complete")]
    [Permission(MesExecutionPermissions.ReportCreate)]
    [OpLog("PDA工位完工报工", "PDA生产执行")]
    public async Task<ApiResult<PdaCommandResponseDto<MesReportDto>>> Complete(
        [FromBody] CompleteReportRequest request,
        CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);
        var key = idempotencyService.RequireIdempotencyKey(Request);

        var res = await ExecuteIdempotentWithoutNestedSqliteTxAsync(
            tenantId,
            pageCode: "mes_workstation",
            commandName: "complete",
            idempotencyKey: key,
            action: () =>
            {
                request.IdempotencyKey = key;
                return reportService.CompleteReportAsync(request, ct);
            },
            ct: ct);

        return ApiResult.Ok(res);
    }

    [HttpPost("exception")]
    [Permission(MesExecutionPermissions.ReportCreate)]
    [OpLog("PDA工位异常提报", "PDA生产执行")]
    public async Task<ApiResult<PdaCommandResponseDto<TaskDto>>> ReportException(
        [FromBody] ReportMesExceptionRequest request,
        CancellationToken ct)
    {
        await MesFeatureGuard.EnsureMesEnabledAsync(db, ResolveTenantId(), ct);
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var res = await idempotencyService.ExecuteIdempotentAsync(
            pageCode: "mes_workstation",
            commandName: "exception",
            idempotencyKey: key,
            bizDedupKey: null,
            action: () => boardService.ReportExceptionAsync(request, ct),
            response: Response,
            ct: ct);
        return ApiResult.Ok(res);
    }

    /// <summary>
    /// 与 <see cref="PdaIdempotencyService"/> 共享 <c>lc_command_request</c> 契约，但避免外层开启显式 <c>SqliteTransaction</c>
    /// 与 <see cref="WorkOrders.Services.MesWorkOrderService.ApplyOperationReportAsync"/> 内部的 <c>UseTranAsync</c> 冲突。
    /// </summary>
    private async Task<PdaCommandResponseDto<T>> ExecuteIdempotentWithoutNestedSqliteTxAsync<T>(
        long tenantId,
        string pageCode,
        string commandName,
        string idempotencyKey,
        Func<Task<T>> action,
        CancellationToken ct)
    {
        var userId = currentUser.UserId ?? 0;
        var cmdType = $"{PdaIdempotencyService.CommandTypePrefix}{commandName.Trim().ToLowerInvariant()}";
        var hasTable = db.DbMaintenance.IsAnyTable("lc_command_request", false);
        var now = DateTime.UtcNow;

        if (hasTable)
        {
            var existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId
                            && r.UserId == userId
                            && r.IdempotencyKey == idempotencyKey
                            && r.ExpireAt > now)
                .OrderByDescending(r => r.Id)
                .FirstAsync(ct);

            if (existing is not null && !string.IsNullOrWhiteSpace(existing.ResultJson))
            {
                var stored = JsonSerializer.Deserialize<PdaCommandResponseDto<T>>(existing.ResultJson, AdminJsonOptions.Default);
                if (stored is not null)
                {
                    Response.Headers[PdaIdempotencyService.ReplayedHeader] = "true";
                    return new PdaCommandResponseDto<T>
                    {
                        Duplicated = true,
                        IdempotencyKey = existing.IdempotencyKey,
                        CommandType = existing.CommandType,
                        ExecutedAt = existing.CreatedAt,
                        Data = stored.Data,
                        GeneratedBarcodes = stored.GeneratedBarcodes ?? []
                    };
                }
            }
        }

        var data = await action();
        now = DateTime.UtcNow;

        var snapshot = new PdaCommandResponseDto<T>
        {
            Duplicated = false,
            IdempotencyKey = idempotencyKey,
            CommandType = cmdType,
            ExecutedAt = now,
            Data = data,
            GeneratedBarcodes = []
        };

        if (hasTable)
        {
            await db.Deleteable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && r.UserId == userId && r.IdempotencyKey == idempotencyKey && r.ExpireAt <= now)
                .ExecuteCommandAsync(ct);

            await db.Insertable(new LcCommandRequest
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                IdempotencyKey = idempotencyKey,
                UserId = userId,
                PageCode = pageCode,
                CommandType = cmdType,
                BizDedupKey = null,
                ResultJson = JsonSerializer.Serialize(snapshot, AdminJsonOptions.Default),
                HttpStatusCode = StatusCodes.Status200OK,
                ExpireAt = now.AddHours(24)
            }).ExecuteCommandAsync(ct);
        }

        return snapshot;
    }
}
