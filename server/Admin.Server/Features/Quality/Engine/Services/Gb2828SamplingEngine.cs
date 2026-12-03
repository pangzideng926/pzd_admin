using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.Quality.Engine.Services;

/// <summary>
/// GB/T 2828.1-2012 一次抽样表计算引擎与正常/加严/放宽转移状态机实现（S6 B6-02）。
/// </summary>
public sealed class Gb2828SamplingEngine(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IParamResolver paramResolver) : ISamplingEngine
{
    private static readonly char[] CodeLetters =
    [
        'A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'J', 'K', 'L', 'M', 'N', 'P', 'Q', 'R'
    ];

    private static readonly int[] NormalSampleSizes =
    [
        2, 3, 5, 8, 13, 20, 32, 50, 80, 125, 200, 315, 500, 800, 1250, 2000
    ];

    private static readonly int[] ReducedSampleSizes =
    [
        2, 2, 2, 3, 5, 8, 13, 20, 32, 50, 80, 125, 200, 315, 500, 800
    ];

    // 与表头 6.5 对齐的偏移量：6.5 -> 0, 4.0 -> -1, ..., 0.065 -> -10
    private static readonly (decimal Aql, int OffsetFrom65)[] SupportedAqlTable =
    [
        (0.065m, -10),
        (0.10m, -9),
        (0.15m, -8),
        (0.25m, -7),
        (0.40m, -6),
        (0.65m, -5),
        (1.0m, -4),
        (1.5m, -3),
        (2.5m, -2),
        (4.0m, -1),
        (6.5m, 0)
    ];

    private static readonly (int MinLot, int MaxLot, char LevelI, char LevelII, char LevelIII)[] LotCodeRanges =
    [
        (2, 8, 'A', 'A', 'B'),
        (9, 15, 'A', 'B', 'C'),
        (16, 25, 'B', 'C', 'D'),
        (26, 50, 'C', 'D', 'E'),
        (51, 90, 'C', 'E', 'F'),
        (91, 150, 'D', 'F', 'G'),
        (151, 280, 'E', 'G', 'H'),
        (281, 500, 'F', 'H', 'J'),
        (501, 1200, 'G', 'J', 'K'),
        (1201, 3200, 'H', 'K', 'L'),
        (3201, 10000, 'J', 'L', 'M'),
        (10001, 35000, 'K', 'M', 'N'),
        (35001, 150000, 'L', 'N', 'P'),
        (150001, 500000, 'M', 'P', 'Q'),
        (500001, int.MaxValue, 'N', 'Q', 'R')
    ];

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public static bool IsSupportedAql(decimal aql)
        => TryResolveAqlOffset(aql, out _, out _);

    public async Task<SamplingCalculateResult> CalculateSamplingAsync(
        SamplingCalculateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LotSize <= 0)
        {
            throw new BizException("批量(LotSize)必须大于 0", 422, 422);
        }

        var tenantId = ResolveTenantId();
        var samplingMode = request.SamplingMode;
        var level = request.InspectionLevel;
        var aql = request.Aql;
        var fixedQty = request.FixedSampleQty;
        var samplePercent = request.SamplePercent;

        if (request.PlanId is > 0)
        {
            var plan = await db.Queryable<QmInspectPlan>()
                .Where(p => p.TenantId == tenantId && p.Id == request.PlanId.Value && !p.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"检验方案 ID={request.PlanId.Value} 不存在", 404, 404);

            samplingMode ??= plan.SamplingMode;
            level ??= plan.InspectionLevel;
            aql ??= plan.DefaultAql;
            fixedQty ??= plan.FixedSampleQty;
            samplePercent ??= plan.SamplePercent;
        }

        var normalizedMode = QmsSamplingModes.Normalize(samplingMode ?? QmsSamplingModes.Aql);
        if (!QmsSamplingModes.IsValid(normalizedMode))
        {
            throw new BizException($"不支持的抽样方式：{samplingMode}", 422, 422);
        }

        var lotInt = (int)Math.Ceiling(request.LotSize);

        if (normalizedMode == QmsSamplingModes.Fixed)
        {
            var requested = fixedQty ?? 0m;
            if (requested <= 0)
            {
                throw new BizException("固定抽样模式下 FixedSampleQty 必须大于 0", 422, 422);
            }

            var rawQty = (int)Math.Ceiling(requested);
            var actualQty = Math.Min(rawQty, lotInt);
            var isFull = rawQty >= lotInt;
            return new SamplingCalculateResult
            {
                SamplingMode = QmsSamplingModes.Fixed,
                LotSize = request.LotSize,
                SampleQty = actualQty,
                IsFullInspection = isFull,
                Description = isFull
                    ? $"固定抽样数量 {rawQty} ≥ 批量 {lotInt}，执行全检 {actualQty} 件"
                    : $"固定抽样 {actualQty} 件"
            };
        }

        if (normalizedMode == QmsSamplingModes.Percent)
        {
            var pct = samplePercent ?? 0m;
            if (pct <= 0 || pct > 100)
            {
                throw new BizException("百分比抽样模式下 SamplePercent 必须在 (0, 100] 之间", 422, 422);
            }

            var rawQty = Math.Max(1, (int)Math.Ceiling(request.LotSize * pct / 100m));
            var actualQty = Math.Min(rawQty, lotInt);
            var isFull = rawQty >= lotInt;
            return new SamplingCalculateResult
            {
                SamplingMode = QmsSamplingModes.Percent,
                LotSize = request.LotSize,
                SampleQty = actualQty,
                IsFullInspection = isFull,
                Description = isFull
                    ? $"按 {pct:G29}% 抽样计算得 {rawQty} 件 ≥ 批量 {lotInt}，执行全检 {actualQty} 件"
                    : $"按 {pct:G29}% 抽样，向上取整得 {actualQty} 件"
            };
        }

        var resolvedSeverity = request.Severity;
        if (string.IsNullOrWhiteSpace(resolvedSeverity) && request.MaterialId is > 0)
        {
            var stage = QmsStages.IsValid(request.Stage) ? QmsStages.Normalize(request.Stage) : QmsStages.Iqc;
            var partnerId = request.PartnerId is > 0 ? request.PartnerId : null;
            var state = await FindSwitchStateAsync(tenantId, stage, request.MaterialId.Value, partnerId, ct);
            resolvedSeverity = state?.CurrentSeverity ?? QmsAqlSeverities.Normal;
        }

        return CalculateGb2828(
            request.LotSize,
            level ?? QmsInspectionLevels.LevelII,
            aql ?? 1.0m,
            resolvedSeverity ?? QmsAqlSeverities.Normal);
    }

    /// <summary>
    /// 纯计算 GB/T 2828.1-2012 样本量字码、一次抽样样本量与 Ac/Re。
    /// </summary>
    public static SamplingCalculateResult CalculateGb2828(
        decimal lotSize,
        string inspectionLevel,
        decimal aql,
        string severity)
    {
        if (lotSize <= 0)
            throw new BizException("批量(LotSize)必须大于 0", 422, 422);

        if (!QmsInspectionLevels.IsValid(inspectionLevel))
            throw new BizException($"无效一般检验水平：{inspectionLevel}（支持 I / II / III）", 422, 422);

        if (!QmsAqlSeverities.IsValid(severity))
            throw new BizException($"无效检验严格度：{severity}（支持 Normal / Tightened / Reduced）", 422, 422);

        if (!TryResolveAqlOffset(aql, out var canonicalAql, out var aqlOffset))
        {
            var supported = string.Join(", ", SupportedAqlTable.Select(x => x.Aql.ToString("G29")));
            throw new BizException($"不支持的 AQL 值：{aql}（支持：{supported}）", 422, 422);
        }

        var normalizedLevel = QmsInspectionLevels.Normalize(inspectionLevel);
        var normalizedSeverity = QmsAqlSeverities.Normalize(severity);

        var lotInt = (int)Math.Ceiling(lotSize);
        var codeLetter = ResolveCodeLetter(lotInt, normalizedLevel);
        var rowIndex = Array.IndexOf(CodeLetters, codeLetter);

        var (redirectedRowIndex, ac, re) = ResolveCellWithArrows(rowIndex, aqlOffset, normalizedSeverity);
        var redirectedCode = CodeLetters[redirectedRowIndex];

        var tableSampleSize = normalizedSeverity == QmsAqlSeverities.Reduced
            ? ReducedSampleSizes[redirectedRowIndex]
            : NormalSampleSizes[redirectedRowIndex];

        var isFullInspection = tableSampleSize >= lotInt;
        var actualSampleQty = Math.Min(tableSampleSize, lotInt);

        var redirectNote = redirectedCode != codeLetter
            ? $"（箭头跳转至字码 {redirectedCode}，标准样本量 {tableSampleSize}）"
            : string.Empty;
        var fullNote = isFullInspection
            ? $"，样本量 ≥ 批量 {lotInt}，截断全检 {actualSampleQty} 件"
            : string.Empty;

        return new SamplingCalculateResult
        {
            SamplingMode = QmsSamplingModes.Aql,
            LotSize = lotSize,
            SampleQty = actualSampleQty,
            IsFullInspection = isFullInspection,
            CodeLetter = codeLetter.ToString(),
            RedirectedCodeLetter = redirectedCode.ToString(),
            InspectionLevel = normalizedLevel,
            Severity = normalizedSeverity,
            Aql = canonicalAql,
            Ac = ac,
            Re = re,
            Description = $"GB/T 2828.1 [{normalizedSeverity}] 水平 {normalizedLevel} / 字码 {codeLetter}{redirectNote} / AQL {canonicalAql:G29}：n={actualSampleQty}, Ac={ac}, Re={re}{fullNote}"
        };
    }

    public async Task<AqlSwitchTransitionResult> RecordInspectionResultAsync(
        RecordInspectionResultRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!QmsStages.IsValid(request.Stage))
            throw new BizException($"无效检验阶段：{request.Stage}", 422, 422);
        if (request.MaterialId <= 0)
            throw new BizException("materialId 必须大于 0", 422, 422);

        var tenantId = ResolveTenantId();
        var stage = QmsStages.Normalize(request.Stage);
        var partnerId = request.PartnerId is > 0 ? request.PartnerId : null;
        var now = DateTime.UtcNow;

        var rules = await ResolveEffectiveRulesAsync(request.MaterialId, partnerId, request.RuleOverrides, ct);

        var state = await FindSwitchStateAsync(tenantId, stage, request.MaterialId, partnerId, ct);
        var isNew = state is null;
        state ??= new QmAqlSwitchState
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Stage = stage,
            MaterialId = request.MaterialId,
            PartnerId = partnerId,
            CurrentSeverity = QmsAqlSeverities.Normal,
            ConsecutiveAccepted = 0,
            RecentResultsJson = "[]",
            ConsecutiveTightenedRejected = 0,
            DiscontinueSuggested = false,
            CreatedAt = now,
            UpdatedAt = now
        };

        var prevSeverity = QmsAqlSeverities.Normalize(state.CurrentSeverity);
        var recent = DeserializeRecent(state.RecentResultsJson);
        recent.Add(new AqlRecentResultItem
        {
            Accepted = request.Accepted,
            DocNo = string.IsNullOrWhiteSpace(request.DocNo) ? null : request.DocNo.Trim(),
            EvaluatedAt = now
        });
        while (recent.Count > rules.NormalToTightenedWindow)
        {
            recent.RemoveAt(0);
        }

        var switched = false;
        var reason = string.Empty;

        switch (prevSeverity)
        {
            case QmsAqlSeverities.Normal:
            {
                if (request.Accepted)
                {
                    state.ConsecutiveAccepted++;
                    if (state.ConsecutiveAccepted >= rules.NormalToReducedAccepts)
                    {
                        state.CurrentSeverity = QmsAqlSeverities.Reduced;
                        state.ConsecutiveAccepted = 0;
                        state.ConsecutiveTightenedRejected = 0;
                        state.DiscontinueSuggested = false;
                        recent.Clear();
                        switched = true;
                        reason = $"正常检验连续 {rules.NormalToReducedAccepts} 批接收，满足放宽条件，转移至放宽检验";
                    }
                    else
                    {
                        reason = $"正常检验接收（连续接收 {state.ConsecutiveAccepted}/{rules.NormalToReducedAccepts} 批）";
                    }
                }
                else
                {
                    state.ConsecutiveAccepted = 0;
                    var rejectsInWindow = recent.Count(r => !r.Accepted);
                    if (rejectsInWindow >= rules.NormalToTightenedRejects)
                    {
                        state.CurrentSeverity = QmsAqlSeverities.Tightened;
                        state.ConsecutiveAccepted = 0;
                        state.ConsecutiveTightenedRejected = 0;
                        state.DiscontinueSuggested = false;
                        recent.Clear();
                        switched = true;
                        reason = $"正常检验近期 {rules.NormalToTightenedWindow} 批内累计 {rejectsInWindow} 批不接收（阈值 {rules.NormalToTightenedRejects}），转移至加严检验";
                    }
                    else
                    {
                        reason = $"正常检验不接收（近期窗口不接收 {rejectsInWindow}/{rules.NormalToTightenedRejects} 批）";
                    }
                }
                break;
            }

            case QmsAqlSeverities.Tightened:
            {
                if (request.Accepted)
                {
                    state.ConsecutiveAccepted++;
                    state.ConsecutiveTightenedRejected = 0;
                    state.DiscontinueSuggested = false;
                    if (state.ConsecutiveAccepted >= rules.TightenedToNormalAccepts)
                    {
                        state.CurrentSeverity = QmsAqlSeverities.Normal;
                        state.ConsecutiveAccepted = 0;
                        recent.Clear();
                        switched = true;
                        reason = $"加严检验连续 {rules.TightenedToNormalAccepts} 批初次检验接收，恢复至正常检验";
                    }
                    else
                    {
                        reason = $"加严检验接收（连续接收 {state.ConsecutiveAccepted}/{rules.TightenedToNormalAccepts} 批）";
                    }
                }
                else
                {
                    state.ConsecutiveAccepted = 0;
                    state.ConsecutiveTightenedRejected++;
                    if (state.ConsecutiveTightenedRejected >= rules.TightenedDiscontinueRejects)
                    {
                        state.DiscontinueSuggested = true;
                        reason = $"加严检验连续 {state.ConsecutiveTightenedRejected} 批不接收（达到暂停阈值 {rules.TightenedDiscontinueRejects}），标记建议暂停检验";
                    }
                    else
                    {
                        reason = $"加严检验不接收（连续不接收 {state.ConsecutiveTightenedRejected}/{rules.TightenedDiscontinueRejects} 批）";
                    }
                }
                break;
            }

            case QmsAqlSeverities.Reduced:
            {
                if (request.Accepted)
                {
                    state.ConsecutiveAccepted++;
                    reason = $"放宽检验接收（累计连续接收 {state.ConsecutiveAccepted} 批）";
                }
                else
                {
                    state.CurrentSeverity = QmsAqlSeverities.Normal;
                    state.ConsecutiveAccepted = 0;
                    state.ConsecutiveTightenedRejected = 0;
                    state.DiscontinueSuggested = false;
                    recent.Clear();
                    switched = true;
                    reason = "放宽检验出现不接收批，立即恢复至正常检验";
                }
                break;
            }
        }

        state.RecentResultsJson = JsonSerializer.Serialize(recent, AdminJsonOptions.Default);
        state.LastEvaluatedAt = now;
        state.UpdatedAt = now;

        if (isNew)
        {
            await db.Insertable(state).ExecuteCommandAsync(ct);
        }
        else
        {
            await db.Updateable(state)
                .UpdateColumns(x => new
                {
                    x.CurrentSeverity,
                    x.ConsecutiveAccepted,
                    x.RecentResultsJson,
                    x.ConsecutiveTightenedRejected,
                    x.DiscontinueSuggested,
                    x.LastEvaluatedAt,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        var dto = await MapSwitchStateDtoAsync(tenantId, state, ct);
        return new AqlSwitchTransitionResult
        {
            PreviousSeverity = prevSeverity,
            CurrentSeverity = state.CurrentSeverity,
            Switched = switched,
            DiscontinueSuggested = state.DiscontinueSuggested,
            TransitionReason = reason,
            State = dto
        };
    }

    public async Task<AqlSwitchStateDto> GetSwitchStateAsync(
        string stage,
        long materialId,
        long? partnerId = null,
        CancellationToken ct = default)
    {
        if (!QmsStages.IsValid(stage))
            throw new BizException($"无效检验阶段：{stage}", 422, 422);
        if (materialId <= 0)
            throw new BizException("materialId 必须大于 0", 422, 422);

        var tenantId = ResolveTenantId();
        var normalizedStage = QmsStages.Normalize(stage);
        var effectivePartnerId = partnerId is > 0 ? partnerId : null;

        var state = await FindSwitchStateAsync(tenantId, normalizedStage, materialId, effectivePartnerId, ct);
        if (state is null)
        {
            state = new QmAqlSwitchState
            {
                Id = 0,
                TenantId = tenantId,
                Stage = normalizedStage,
                MaterialId = materialId,
                PartnerId = effectivePartnerId,
                CurrentSeverity = QmsAqlSeverities.Normal,
                ConsecutiveAccepted = 0,
                RecentResultsJson = "[]",
                ConsecutiveTightenedRejected = 0,
                DiscontinueSuggested = false
            };
        }

        return await MapSwitchStateDtoAsync(tenantId, state, ct);
    }

    public async Task<AqlSwitchStateDto> ResetSwitchStateAsync(
        string stage,
        long materialId,
        long? partnerId = null,
        string? targetSeverity = null,
        CancellationToken ct = default)
    {
        if (!QmsStages.IsValid(stage))
            throw new BizException($"无效检验阶段：{stage}", 422, 422);
        if (materialId <= 0)
            throw new BizException("materialId 必须大于 0", 422, 422);

        var severity = string.IsNullOrWhiteSpace(targetSeverity)
            ? QmsAqlSeverities.Normal
            : QmsAqlSeverities.Normalize(targetSeverity);
        if (!QmsAqlSeverities.IsValid(severity))
            throw new BizException($"无效目标严格度：{targetSeverity}", 422, 422);

        var tenantId = ResolveTenantId();
        var normalizedStage = QmsStages.Normalize(stage);
        var effectivePartnerId = partnerId is > 0 ? partnerId : null;
        var now = DateTime.UtcNow;

        var state = await FindSwitchStateAsync(tenantId, normalizedStage, materialId, effectivePartnerId, ct);
        if (state is null)
        {
            state = new QmAqlSwitchState
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Stage = normalizedStage,
                MaterialId = materialId,
                PartnerId = effectivePartnerId,
                CurrentSeverity = severity,
                ConsecutiveAccepted = 0,
                RecentResultsJson = "[]",
                ConsecutiveTightenedRejected = 0,
                DiscontinueSuggested = false,
                LastEvaluatedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(state).ExecuteCommandAsync(ct);
        }
        else
        {
            state.CurrentSeverity = severity;
            state.ConsecutiveAccepted = 0;
            state.RecentResultsJson = "[]";
            state.ConsecutiveTightenedRejected = 0;
            state.DiscontinueSuggested = false;
            state.LastEvaluatedAt = now;
            state.UpdatedAt = now;

            await db.Updateable(state)
                .UpdateColumns(x => new
                {
                    x.CurrentSeverity,
                    x.ConsecutiveAccepted,
                    x.RecentResultsJson,
                    x.ConsecutiveTightenedRejected,
                    x.DiscontinueSuggested,
                    x.LastEvaluatedAt,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        return await MapSwitchStateDtoAsync(tenantId, state, ct);
    }

    private async Task<QmAqlSwitchState?> FindSwitchStateAsync(
        long tenantId,
        string stage,
        long materialId,
        long? partnerId,
        CancellationToken ct)
    {
        var q = db.Queryable<QmAqlSwitchState>()
            .Where(s => s.TenantId == tenantId && !s.IsDeleted && s.Stage == stage && s.MaterialId == materialId);

        q = partnerId.HasValue
            ? q.Where(s => s.PartnerId == partnerId.Value)
            : q.Where(s => s.PartnerId == null);

        return await q.FirstAsync(ct);
    }

    private async Task<AqlSwitchStateDto> MapSwitchStateDtoAsync(
        long tenantId,
        QmAqlSwitchState state,
        CancellationToken ct)
    {
        var mat = await db.Queryable<MdMaterial>()
            .Where(m => m.TenantId == tenantId && m.Id == state.MaterialId && !m.IsDeleted)
            .FirstAsync(ct);

        MdPartner? partner = null;
        if (state.PartnerId is > 0)
        {
            partner = await db.Queryable<MdPartner>()
                .Where(p => p.TenantId == tenantId && p.Id == state.PartnerId.Value && !p.IsDeleted)
                .FirstAsync(ct);
        }

        return new AqlSwitchStateDto
        {
            Id = state.Id,
            Stage = state.Stage,
            MaterialId = state.MaterialId,
            MaterialCode = mat?.Code,
            MaterialName = mat?.Name,
            PartnerId = state.PartnerId,
            PartnerCode = partner?.Code,
            PartnerName = partner?.Name,
            CurrentSeverity = state.CurrentSeverity,
            ConsecutiveAccepted = state.ConsecutiveAccepted,
            ConsecutiveTightenedRejected = state.ConsecutiveTightenedRejected,
            DiscontinueSuggested = state.DiscontinueSuggested,
            LastEvaluatedAt = state.LastEvaluatedAt,
            RecentResults = DeserializeRecent(state.RecentResultsJson)
        };
    }

    private sealed record EffectiveSwitchRules(
        int NormalToTightenedRejects,
        int NormalToTightenedWindow,
        int TightenedToNormalAccepts,
        int NormalToReducedAccepts,
        int TightenedDiscontinueRejects);

    private async Task<EffectiveSwitchRules> ResolveEffectiveRulesAsync(
        long materialId,
        long? partnerId,
        AqlSwitchRuleOptions? overrides,
        CancellationToken ct)
    {
        var ctx = new ParamResolveContext(MaterialId: materialId, PartnerId: partnerId);

        var n2tRejects = overrides?.NormalToTightenedRejects
            ?? await paramResolver.GetAsync<int>(QmsEngineParamKeys.AqlNormalToTightenedRejects, ctx, ct);
        var n2tWindow = overrides?.NormalToTightenedWindow
            ?? await paramResolver.GetAsync<int>(QmsEngineParamKeys.AqlNormalToTightenedWindow, ctx, ct);
        var t2nAccepts = overrides?.TightenedToNormalAccepts
            ?? await paramResolver.GetAsync<int>(QmsEngineParamKeys.AqlTightenedToNormalAccepts, ctx, ct);
        var n2rAccepts = overrides?.NormalToReducedAccepts
            ?? await paramResolver.GetAsync<int>(QmsEngineParamKeys.AqlNormalToReducedAccepts, ctx, ct);
        var tDiscontinue = overrides?.TightenedDiscontinueRejects
            ?? await paramResolver.GetAsync<int>(QmsEngineParamKeys.AqlTightenedDiscontinueRejects, ctx, ct);

        return new EffectiveSwitchRules(
            NormalToTightenedRejects: Math.Max(1, n2tRejects),
            NormalToTightenedWindow: Math.Max(1, n2tWindow),
            TightenedToNormalAccepts: Math.Max(1, t2nAccepts),
            NormalToReducedAccepts: Math.Max(1, n2rAccepts),
            TightenedDiscontinueRejects: Math.Max(1, tDiscontinue));
    }

    private static List<AqlRecentResultItem> DeserializeRecent(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<AqlRecentResultItem>>(json, AdminJsonOptions.Default) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static bool TryResolveAqlOffset(decimal aql, out decimal canonicalAql, out int offset)
    {
        foreach (var (candidate, off) in SupportedAqlTable)
        {
            if (Math.Abs(aql - candidate) < 0.0001m)
            {
                canonicalAql = candidate;
                offset = off;
                return true;
            }
        }

        canonicalAql = 0m;
        offset = 0;
        return false;
    }

    private static char ResolveCodeLetter(int lotSize, string level)
    {
        foreach (var range in LotCodeRanges)
        {
            if (lotSize <= range.MaxLot)
            {
                return level switch
                {
                    QmsInspectionLevels.LevelI => range.LevelI,
                    QmsInspectionLevels.LevelIII => range.LevelIII,
                    _ => range.LevelII
                };
            }
        }

        return level switch
        {
            QmsInspectionLevels.LevelI => 'N',
            QmsInspectionLevels.LevelIII => 'R',
            _ => 'Q'
        };
    }

    private enum CellKind { Plan, ArrowUp, ArrowDown }

    private static (int RowIndex, int Ac, int Re) ResolveCellWithArrows(
        int startRowIndex,
        int aqlOffset,
        string severity)
    {
        var row = startRowIndex;
        for (var guard = 0; guard < CodeLetters.Length; guard++)
        {
            var (kind, ac, re) = EvaluateCell(row, aqlOffset, severity);
            switch (kind)
            {
                case CellKind.Plan:
                    return (row, ac, re);
                case CellKind.ArrowDown:
                    if (row >= CodeLetters.Length - 1)
                        return (row, 0, 1);
                    row++;
                    break;
                case CellKind.ArrowUp:
                    if (row <= 0)
                        return (row, 0, 1);
                    row--;
                    break;
            }
        }

        return (startRowIndex, 0, 1);
    }

    /// <summary>
    /// 按 GB/T 2828.1-2012 (ISO 2859-1:1999) 表 2-A（正常）、表 2-B（加严）、表 2-C（放宽）判定单元格。
    /// </summary>
    private static (CellKind Kind, int Ac, int Re) EvaluateCell(int rowIndex, int aqlOffset, string severity)
    {
        var k = rowIndex + aqlOffset;

        return severity switch
        {
            QmsAqlSeverities.Normal => k switch
            {
                < 0 => (CellKind.ArrowDown, 0, 0),
                0 => (CellKind.Plan, 0, 1),
                1 => (CellKind.ArrowUp, 0, 0),
                2 => (CellKind.ArrowDown, 0, 0),
                3 => (CellKind.Plan, 1, 2),
                4 => (CellKind.Plan, 2, 3),
                5 => (CellKind.Plan, 3, 4),
                6 => (CellKind.Plan, 5, 6),
                7 => (CellKind.Plan, 7, 8),
                8 => (CellKind.Plan, 10, 11),
                9 => (CellKind.Plan, 14, 15),
                10 => (CellKind.Plan, 21, 22),
                _ => (CellKind.ArrowUp, 0, 0)
            },
            QmsAqlSeverities.Tightened => k switch
            {
                < 1 => (CellKind.ArrowDown, 0, 0),
                1 => (CellKind.Plan, 0, 1),
                2 => (CellKind.ArrowUp, 0, 0),
                3 => (CellKind.ArrowDown, 0, 0),
                4 => (CellKind.Plan, 1, 2),
                5 => (CellKind.Plan, 2, 3),
                6 => (CellKind.Plan, 3, 4),
                7 => (CellKind.Plan, 5, 6),
                8 => (CellKind.Plan, 8, 9),
                9 => (CellKind.Plan, 12, 13),
                10 => (CellKind.Plan, 18, 19),
                _ => (CellKind.ArrowUp, 0, 0)
            },
            QmsAqlSeverities.Reduced => k switch
            {
                < 2 => (CellKind.ArrowDown, 0, 0),
                2 => (CellKind.Plan, 0, 1),
                3 => (CellKind.ArrowUp, 0, 0),
                4 => (CellKind.Plan, 1, 2),
                5 => (CellKind.Plan, 2, 3),
                6 => (CellKind.Plan, 3, 4),
                7 => (CellKind.Plan, 5, 6),
                8 => (CellKind.Plan, 6, 7),
                9 => (CellKind.Plan, 8, 9),
                10 => (CellKind.Plan, 10, 11),
                _ => (CellKind.ArrowUp, 0, 0)
            },
            _ => (CellKind.Plan, 0, 1)
        };
    }
}
