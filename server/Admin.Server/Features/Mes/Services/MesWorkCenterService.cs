using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Services;

/// <summary>
/// MES 工作中心主数据、工序绑定与简化班次日历服务实现。
/// 所有读写入口均受 <see cref="MesFeatureGuard"/> 保护。
/// </summary>
public sealed class MesWorkCenterService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IMesWorkCenterService
{
    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<PagedResult<WorkCenterDto>> GetWorkCentersAsync(WorkCenterQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesWorkCenter>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x => x.Code.Contains(kw) || x.Name.Contains(kw));
        }

        if (!string.IsNullOrWhiteSpace(query.CenterType))
        {
            var centerType = WorkCenterTypes.Normalize(query.CenterType);
            q = q.Where(x => x.CenterType == centerType);
        }

        if (query.Status.HasValue)
        {
            q = q.Where(x => x.Status == query.Status.Value);
        }

        if (query.WarehouseId is > 0)
        {
            q = q.Where(x => x.WarehouseId == query.WarehouseId.Value);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(x => x.Code)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapWorkCenterDtosAsync(tenantId, rows, ct);
        return new PagedResult<WorkCenterDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<IReadOnlyList<WorkCenterOptionDto>> GetWorkCenterOptionsAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var rows = await db.Queryable<MesWorkCenter>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Status == MasterDataStatus.Enabled)
            .OrderBy(x => x.Code)
            .ToListAsync(ct);

        return rows.Select(x => new WorkCenterOptionDto
        {
            Id = x.Id,
            Code = x.Code,
            Name = x.Name,
            CenterType = x.CenterType,
            WarehouseId = x.WarehouseId,
            LocationId = x.LocationId,
            EquipmentId = x.EquipmentId
        }).ToList();
    }

    public async Task<WorkCenterDto> GetWorkCenterByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireWorkCenterAsync(tenantId, id, ct);
        var mapped = await MapWorkCenterDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<WorkCenterDto> CreateWorkCenterAsync(SaveWorkCenterRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var (code, name, centerType, warehouseId, locationId) = await ValidateWorkCenterRequestAsync(
            tenantId, null, request, ct);

        var now = DateTime.UtcNow;
        var entity = new MesWorkCenter
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            OrgId = request.OrgId is > 0 ? request.OrgId.Value : (currentUser.OrgId ?? 0),
            Code = code,
            Name = name,
            CenterType = centerType,
            WarehouseId = warehouseId,
            LocationId = locationId,
            DailyCapacityHours = request.DailyCapacityHours,
            HourlyRate = request.HourlyRate,
            EquipmentId = request.EquipmentId is > 0 ? request.EquipmentId : null,
            Status = request.Status,
            Remark = NormalizeOptional(request.Remark),
            CreatedAt = now,
            UpdatedAt = now
        };

        var opItems = request.Operations;
        if (opItems is { Count: > 0 })
        {
            await ValidateOperationBindItemsAsync(tenantId, opItems, ct);
        }

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (opItems is { Count: > 0 })
            {
                var bindings = BuildOperationBindings(tenantId, entity.Id, opItems, now);
                await db.Insertable(bindings).ExecuteCommandAsync(ct);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("创建工作中心失败");

        return await GetWorkCenterByIdAsync(entity.Id, ct);
    }

    public async Task<WorkCenterDto> UpdateWorkCenterAsync(long id, SaveWorkCenterRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireWorkCenterAsync(tenantId, id, ct);
        var (code, name, centerType, warehouseId, locationId) = await ValidateWorkCenterRequestAsync(
            tenantId, id, request, ct);

        var opItems = request.Operations;
        if (opItems is not null)
        {
            await ValidateOperationBindItemsAsync(tenantId, opItems, ct);
        }

        var now = DateTime.UtcNow;
        if (request.OrgId is > 0)
        {
            entity.OrgId = request.OrgId.Value;
        }
        entity.Code = code;
        entity.Name = name;
        entity.CenterType = centerType;
        entity.WarehouseId = warehouseId;
        entity.LocationId = locationId;
        entity.DailyCapacityHours = request.DailyCapacityHours;
        entity.HourlyRate = request.HourlyRate;
        entity.EquipmentId = request.EquipmentId is > 0 ? request.EquipmentId : null;
        entity.Status = request.Status;
        entity.Remark = NormalizeOptional(request.Remark);
        entity.UpdatedAt = now;

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.Updateable(entity)
                .UpdateColumns(x => new
                {
                    x.OrgId,
                    x.Code,
                    x.Name,
                    x.CenterType,
                    x.WarehouseId,
                    x.LocationId,
                    x.DailyCapacityHours,
                    x.HourlyRate,
                    x.EquipmentId,
                    x.Status,
                    x.Remark,
                    x.UpdatedAt,
                    x.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            if (opItems is not null)
            {
                await ReplaceOperationBindingsInTranAsync(tenantId, entity.Id, opItems, now, ct);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("更新工作中心失败");

        return await GetWorkCenterByIdAsync(entity.Id, ct);
    }

    public async Task DeleteWorkCenterAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireWorkCenterAsync(tenantId, id, ct);

        var hasShiftRefs = await db.Queryable<MesShiftCalendar>()
            .AnyAsync(s => s.TenantId == tenantId && s.WorkCenterId == entity.Id && !s.IsDeleted, ct);
        if (hasShiftRefs)
        {
            throw new BizException("该工作中心下存在关联班次日历，请先删除相关班次");
        }

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.SoftDeleteByIdAsync<MesWorkCenter>(entity.Id, currentUser.UserId);
            await db.Deleteable<MesWorkCenterOperation>()
                .Where(x => x.TenantId == tenantId && x.WorkCenterId == entity.Id)
                .ExecuteCommandAsync(ct);
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("删除工作中心失败");
    }

    public async Task<IReadOnlyList<WorkCenterOperationDto>> GetWorkCenterOperationsAsync(long workCenterId, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        await RequireWorkCenterAsync(tenantId, workCenterId, ct);
        return await LoadWorkCenterOperationsAsync(tenantId, [workCenterId], ct);
    }

    public async Task<IReadOnlyList<WorkCenterOperationDto>> SetWorkCenterOperationsAsync(
        long workCenterId,
        SetWorkCenterOperationsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        await RequireWorkCenterAsync(tenantId, workCenterId, ct);
        var items = request.Operations ?? [];
        await ValidateOperationBindItemsAsync(tenantId, items, ct);

        var now = DateTime.UtcNow;
        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await ReplaceOperationBindingsInTranAsync(tenantId, workCenterId, items, now, ct);
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("设置工作中心工序失败");

        return await LoadWorkCenterOperationsAsync(tenantId, [workCenterId], ct);
    }

    public async Task<IReadOnlyList<WorkCenterOperationDto>> BindWorkCenterOperationAsync(
        long workCenterId,
        WorkCenterOperationBindItem item,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        await RequireWorkCenterAsync(tenantId, workCenterId, ct);
        await ValidateOperationBindItemsAsync(tenantId, [item], ct);

        var now = DateTime.UtcNow;
        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            if (item.IsPrimary)
            {
                await db.Updateable<MesWorkCenterOperation>()
                    .SetColumns(x => new MesWorkCenterOperation { IsPrimary = false, UpdatedAt = now })
                    .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId && !x.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }

            var existing = await db.Queryable<MesWorkCenterOperation>()
                .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId && x.OperationId == item.OperationId && !x.IsDeleted)
                .FirstAsync(ct);

            if (existing is not null)
            {
                existing.IsPrimary = item.IsPrimary;
                existing.Priority = item.Priority;
                existing.Remark = NormalizeOptional(item.Remark);
                existing.UpdatedAt = now;
                await db.Updateable(existing)
                    .UpdateColumns(x => new { x.IsPrimary, x.Priority, x.Remark, x.UpdatedAt, x.UpdatedBy })
                    .ExecuteCommandAsync(ct);
            }
            else
            {
                await db.Insertable(new MesWorkCenterOperation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    WorkCenterId = workCenterId,
                    OperationId = item.OperationId,
                    IsPrimary = item.IsPrimary,
                    Priority = item.Priority,
                    Remark = NormalizeOptional(item.Remark),
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync(ct);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("绑定工作中心工序失败");

        return await LoadWorkCenterOperationsAsync(tenantId, [workCenterId], ct);
    }

    public async Task<IReadOnlyList<WorkCenterOperationDto>> UnbindWorkCenterOperationAsync(
        long workCenterId,
        long operationId,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        await RequireWorkCenterAsync(tenantId, workCenterId, ct);

        var affected = await db.Deleteable<MesWorkCenterOperation>()
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId && x.OperationId == operationId)
            .ExecuteCommandAsync(ct);

        if (affected == 0)
        {
            throw new BizException("未找到该工作中心工序绑定关系", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        return await LoadWorkCenterOperationsAsync(tenantId, [workCenterId], ct);
    }

    public async Task<PagedResult<ShiftCalendarDto>> GetShiftsAsync(ShiftCalendarQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesShiftCalendar>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x => x.ShiftCode.Contains(kw) || x.ShiftName.Contains(kw));
        }

        if (query.GlobalOnly == true)
        {
            q = q.Where(x => x.WorkCenterId == null);
        }
        else if (query.WorkCenterId is > 0)
        {
            q = q.Where(x => x.WorkCenterId == query.WorkCenterId.Value);
        }

        if (query.Status.HasValue)
        {
            q = q.Where(x => x.Status == query.Status.Value);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(x => x.WorkCenterId)
            .OrderBy(x => x.StartTime)
            .OrderBy(x => x.ShiftCode)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapShiftDtosAsync(tenantId, rows, ct);
        return new PagedResult<ShiftCalendarDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<ShiftCalendarDto> GetShiftByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireShiftAsync(tenantId, id, ct);
        var mapped = await MapShiftDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<ShiftCalendarDto> CreateShiftAsync(SaveShiftCalendarRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var validated = await ValidateShiftRequestAsync(tenantId, null, request, ct);
        var now = DateTime.UtcNow;

        var entity = new MesShiftCalendar
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            WorkCenterId = validated.WorkCenterId,
            ShiftCode = validated.ShiftCode,
            ShiftName = validated.ShiftName,
            StartTime = validated.StartTime,
            EndTime = validated.EndTime,
            WorkMinutes = validated.WorkMinutes,
            WorkDays = validated.WorkDays,
            Status = request.Status,
            Remark = NormalizeOptional(request.Remark),
            CreatedAt = now,
            UpdatedAt = now
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return await GetShiftByIdAsync(entity.Id, ct);
    }

    public async Task<ShiftCalendarDto> UpdateShiftAsync(long id, SaveShiftCalendarRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireShiftAsync(tenantId, id, ct);
        var validated = await ValidateShiftRequestAsync(tenantId, id, request, ct);

        entity.WorkCenterId = validated.WorkCenterId;
        entity.ShiftCode = validated.ShiftCode;
        entity.ShiftName = validated.ShiftName;
        entity.StartTime = validated.StartTime;
        entity.EndTime = validated.EndTime;
        entity.WorkMinutes = validated.WorkMinutes;
        entity.WorkDays = validated.WorkDays;
        entity.Status = request.Status;
        entity.Remark = NormalizeOptional(request.Remark);
        entity.UpdatedAt = DateTime.UtcNow;

        await db.Updateable(entity)
            .UpdateColumns(x => new
            {
                x.WorkCenterId,
                x.ShiftCode,
                x.ShiftName,
                x.StartTime,
                x.EndTime,
                x.WorkMinutes,
                x.WorkDays,
                x.Status,
                x.Remark,
                x.UpdatedAt,
                x.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetShiftByIdAsync(entity.Id, ct);
    }

    public async Task DeleteShiftAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireShiftAsync(tenantId, id, ct);
        await db.SoftDeleteByIdAsync<MesShiftCalendar>(entity.Id, currentUser.UserId);
    }

    // ==================== 内部校验与映射辅助 ====================

    private async Task<MesWorkCenter> RequireWorkCenterAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesWorkCenter>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("工作中心不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesShiftCalendar> RequireShiftAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesShiftCalendar>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("班次日历不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<(string Code, string Name, string CenterType, long? WarehouseId, long? LocationId)> ValidateWorkCenterRequestAsync(
        long tenantId,
        long? excludeId,
        SaveWorkCenterRequest request,
        CancellationToken ct)
    {
        var code = request.Code?.Trim() ?? string.Empty;
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(code))
            throw new BizException("工作中心编码不能为空");
        if (code.Length > 64)
            throw new BizException("工作中心编码长度不能超过 64 个字符");
        if (string.IsNullOrWhiteSpace(name))
            throw new BizException("工作中心名称不能为空");
        if (name.Length > 120)
            throw new BizException("工作中心名称长度不能超过 120 个字符");

        if (!WorkCenterTypes.IsValid(request.CenterType))
            throw new BizException("工作中心类型只能为 workshop、line、cell 或 station");
        var centerType = WorkCenterTypes.Normalize(request.CenterType);

        if (!MasterDataStatus.IsValid(request.Status))
            throw new BizException("状态只能为 0（停用）或 1（启用）");

        if (request.DailyCapacityHours is < 0m or > 24m)
            throw new BizException("日标准产能工时必须在 0 到 24 小时之间");

        if (request.HourlyRate is < 0m)
            throw new BizException("小时费率不能为负数");

        var codeConflictQuery = db.Queryable<MesWorkCenter>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Code == code);
        if (excludeId.HasValue)
        {
            var eid = excludeId.Value;
            codeConflictQuery = codeConflictQuery.Where(x => x.Id != eid);
        }

        var codeConflict = await codeConflictQuery.AnyAsync(ct);
        if (codeConflict)
            throw new BizException($"工作中心编码 '{code}' 已存在");

        long? warehouseId = request.WarehouseId is > 0 ? request.WarehouseId.Value : null;
        long? locationId = request.LocationId is > 0 ? request.LocationId.Value : null;

        if (warehouseId.HasValue)
        {
            var whExists = await db.Queryable<MdWarehouse>()
                .AnyAsync(w => w.Id == warehouseId.Value && w.TenantId == tenantId && !w.IsDeleted, ct);
            if (!whExists)
                throw new BizException("指定的默认线边仓不存在");
        }

        if (locationId.HasValue)
        {
            var loc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == locationId.Value && l.TenantId == tenantId && !l.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的默认线边库位不存在");

            if (warehouseId.HasValue && loc.WarehouseId != warehouseId.Value)
                throw new BizException("默认线边库位不属于指定的线边仓");
        }

        return (code, name, centerType, warehouseId, locationId);
    }

    private async Task ValidateOperationBindItemsAsync(
        long tenantId,
        IReadOnlyList<WorkCenterOperationBindItem> items,
        CancellationToken ct)
    {
        if (items.Count == 0)
            return;

        if (items.Count(i => i.IsPrimary) > 1)
            throw new BizException("每个工作中心最多只能设置一个主工序");

        var opIds = items.Select(i => i.OperationId).ToList();
        if (opIds.Any(id => id <= 0))
            throw new BizException("工序 ID 无效");

        if (opIds.Count != opIds.Distinct().Count())
            throw new BizException("同一工作中心不能重复绑定相同工序");

        var validCount = await db.Queryable<MdOperation>()
            .Where(o => o.TenantId == tenantId && !o.IsDeleted && opIds.Contains(o.Id))
            .CountAsync(ct);

        if (validCount != opIds.Count)
            throw new BizException("包含不存在的工序");
    }

    private async Task ReplaceOperationBindingsInTranAsync(
        long tenantId,
        long workCenterId,
        IReadOnlyList<WorkCenterOperationBindItem> items,
        DateTime now,
        CancellationToken ct)
    {
        await db.Deleteable<MesWorkCenterOperation>()
            .Where(x => x.TenantId == tenantId && x.WorkCenterId == workCenterId)
            .ExecuteCommandAsync(ct);

        if (items.Count > 0)
        {
            var bindings = BuildOperationBindings(tenantId, workCenterId, items, now);
            await db.Insertable(bindings).ExecuteCommandAsync(ct);
        }
    }

    private static List<MesWorkCenterOperation> BuildOperationBindings(
        long tenantId,
        long workCenterId,
        IReadOnlyList<WorkCenterOperationBindItem> items,
        DateTime now)
        => items.Select(i => new MesWorkCenterOperation
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            WorkCenterId = workCenterId,
            OperationId = i.OperationId,
            IsPrimary = i.IsPrimary,
            Priority = i.Priority,
            Remark = NormalizeOptional(i.Remark),
            CreatedAt = now,
            UpdatedAt = now
        }).ToList();

    private async Task<(long? WorkCenterId, string ShiftCode, string ShiftName, string StartTime, string EndTime, int WorkMinutes, string WorkDays)> ValidateShiftRequestAsync(
        long tenantId,
        long? excludeId,
        SaveShiftCalendarRequest request,
        CancellationToken ct)
    {
        var shiftCode = request.ShiftCode?.Trim() ?? string.Empty;
        var shiftName = request.ShiftName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(shiftCode))
            throw new BizException("班次编码不能为空");
        if (shiftCode.Length > 64)
            throw new BizException("班次编码长度不能超过 64 个字符");
        if (string.IsNullOrWhiteSpace(shiftName))
            throw new BizException("班次名称不能为空");
        if (shiftName.Length > 120)
            throw new BizException("班次名称长度不能超过 120 个字符");

        if (!MasterDataStatus.IsValid(request.Status))
            throw new BizException("状态只能为 0（停用）或 1（启用）");

        long? workCenterId = request.WorkCenterId is > 0 ? request.WorkCenterId.Value : null;
        if (workCenterId.HasValue)
        {
            await RequireWorkCenterAsync(tenantId, workCenterId.Value, ct);
        }

        var shiftConflictQuery = db.Queryable<MesShiftCalendar>()
            .Where(s => s.TenantId == tenantId && !s.IsDeleted && s.ShiftCode == shiftCode);
        if (workCenterId.HasValue)
        {
            var wcId = workCenterId.Value;
            shiftConflictQuery = shiftConflictQuery.Where(s => s.WorkCenterId == wcId);
        }
        else
        {
            shiftConflictQuery = shiftConflictQuery.Where(s => s.WorkCenterId == null);
        }

        if (excludeId.HasValue)
        {
            var eid = excludeId.Value;
            shiftConflictQuery = shiftConflictQuery.Where(s => s.Id != eid);
        }

        var codeConflict = await shiftConflictQuery.AnyAsync(ct);

        if (codeConflict)
            throw new BizException($"班次编码 '{shiftCode}' 在当前适用范围内已存在");

        var startTime = ParseTimeOnly(request.StartTime, "开始时间");
        var endTime = ParseTimeOnly(request.EndTime, "结束时间");

        int workMinutes;
        if (request.WorkMinutes is > 0)
        {
            if (request.WorkMinutes.Value > 1440)
                throw new BizException("有效工作分钟数不能超过 1440 分钟");
            workMinutes = request.WorkMinutes.Value;
        }
        else if (request.WorkMinutes is < 0)
        {
            throw new BizException("有效工作分钟数不能为负数");
        }
        else
        {
            var diff = endTime.ToTimeSpan() - startTime.ToTimeSpan();
            if (diff <= TimeSpan.Zero)
            {
                diff += TimeSpan.FromHours(24);
            }
            workMinutes = (int)diff.TotalMinutes;
        }

        var workDays = NormalizeWorkDays(request.WorkDays);

        return (
            workCenterId,
            shiftCode,
            shiftName,
            startTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            endTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            workMinutes,
            workDays);
    }

    private static TimeOnly ParseTimeOnly(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new BizException($"{fieldName}不能为空");

        var trimmed = raw.Trim();
        if (TimeOnly.TryParseExact(trimmed, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return parsed;

        throw new BizException($"{fieldName}格式须为 HH:mm（例如 08:00）");
    }

    private static string NormalizeWorkDays(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "1,2,3,4,5";

        var tokens = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            throw new BizException("工作日不能为空（示例：1,2,3,4,5）");

        var days = new SortedSet<int>();
        foreach (var token in tokens)
        {
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day) || day is < 1 or > 7)
                throw new BizException("工作日只能包含 1 到 7 的星期编号");
            days.Add(day);
        }

        return string.Join(",", days.Select(d => d.ToString(CultureInfo.InvariantCulture)));
    }

    private async Task<List<WorkCenterDto>> MapWorkCenterDtosAsync(
        long tenantId,
        IReadOnlyList<MesWorkCenter> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var whIds = rows.Where(x => x.WarehouseId is > 0).Select(x => x.WarehouseId!.Value).Distinct().ToList();
        var locIds = rows.Where(x => x.LocationId is > 0).Select(x => x.LocationId!.Value).Distinct().ToList();
        var wcIds = rows.Select(x => x.Id).ToList();

        var warehouses = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();

        var locations = locIds.Count > 0
            ? (await db.Queryable<MdLocation>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted && locIds.Contains(l.Id))
                .ToListAsync(ct))
                .ToDictionary(l => l.Id)
            : new Dictionary<long, MdLocation>();

        var allOps = await LoadWorkCenterOperationsAsync(tenantId, wcIds, ct);
        var opsByWc = allOps.GroupBy(o => o.WorkCenterId).ToDictionary(g => g.Key, g => (IReadOnlyList<WorkCenterOperationDto>)g.ToList());

        return rows.Select(x =>
        {
            MdWarehouse? wh = x.WarehouseId.HasValue && warehouses.TryGetValue(x.WarehouseId.Value, out var w) ? w : null;
            MdLocation? loc = x.LocationId.HasValue && locations.TryGetValue(x.LocationId.Value, out var l) ? l : null;
            opsByWc.TryGetValue(x.Id, out var ops);

            return new WorkCenterDto
            {
                Id = x.Id,
                OrgId = x.OrgId,
                Code = x.Code,
                Name = x.Name,
                CenterType = x.CenterType,
                WarehouseId = x.WarehouseId,
                WarehouseCode = wh?.Code,
                WarehouseName = wh?.Name,
                LocationId = x.LocationId,
                LocationCode = loc?.Code,
                LocationName = loc?.Name,
                DailyCapacityHours = x.DailyCapacityHours,
                HourlyRate = x.HourlyRate,
                EquipmentId = x.EquipmentId,
                Status = x.Status,
                Remark = x.Remark,
                Operations = ops ?? [],
                CreatedAt = x.CreatedAt,
                UpdatedAt = x.UpdatedAt
            };
        }).ToList();
    }

    private async Task<IReadOnlyList<WorkCenterOperationDto>> LoadWorkCenterOperationsAsync(
        long tenantId,
        IReadOnlyList<long> workCenterIds,
        CancellationToken ct)
    {
        if (workCenterIds.Count == 0)
            return [];

        var bindings = await db.Queryable<MesWorkCenterOperation>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && workCenterIds.Contains(x.WorkCenterId))
            .OrderByDescending(x => x.IsPrimary)
            .OrderBy(x => x.Priority)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        if (bindings.Count == 0)
            return [];

        var opIds = bindings.Select(b => b.OperationId).Distinct().ToList();
        var ops = (await db.Queryable<MdOperation>()
                .Where(o => o.TenantId == tenantId && !o.IsDeleted && opIds.Contains(o.Id))
                .ToListAsync(ct))
            .ToDictionary(o => o.Id);

        return bindings.Select(b =>
        {
            ops.TryGetValue(b.OperationId, out var op);
            return new WorkCenterOperationDto
            {
                Id = b.Id,
                WorkCenterId = b.WorkCenterId,
                OperationId = b.OperationId,
                OperationCode = op?.Code ?? string.Empty,
                OperationName = op?.Name ?? string.Empty,
                IsPrimary = b.IsPrimary,
                Priority = b.Priority,
                Remark = b.Remark
            };
        }).ToList();
    }

    private async Task<List<ShiftCalendarDto>> MapShiftDtosAsync(
        long tenantId,
        IReadOnlyList<MesShiftCalendar> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var wcIds = rows.Where(x => x.WorkCenterId is > 0).Select(x => x.WorkCenterId!.Value).Distinct().ToList();
        var workCenters = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        return rows.Select(x =>
        {
            MesWorkCenter? wc = x.WorkCenterId.HasValue && workCenters.TryGetValue(x.WorkCenterId.Value, out var w) ? w : null;
            return new ShiftCalendarDto
            {
                Id = x.Id,
                WorkCenterId = x.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                ShiftCode = x.ShiftCode,
                ShiftName = x.ShiftName,
                StartTime = x.StartTime,
                EndTime = x.EndTime,
                WorkMinutes = x.WorkMinutes,
                WorkDays = x.WorkDays,
                Status = x.Status,
                Remark = x.Remark,
                CreatedAt = x.CreatedAt,
                UpdatedAt = x.UpdatedAt
            };
        }).ToList();
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
