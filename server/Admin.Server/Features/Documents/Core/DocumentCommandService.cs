using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using SqlSugar;

namespace Admin.Server.Features.Documents.Core;

/// <summary>
/// 通用单据命令服务实现（Spec §12.1 &amp; §12.7）：
/// 完全由 <see cref="DocTypeDefinition"/> 声明、<see cref="IDocumentGate"/> 与 <see cref="IDocumentExtension"/> 驱动，
/// 内部不包含任何针对具体单据类型的硬编码分支。
/// </summary>
public sealed class DocumentCommandService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    IDocTypeRegistry registry,
    DocumentRepository repository,
    IEnumerable<IDocumentGate> gates,
    IEnumerable<IDocumentExtension> extensions,
    ISerialNumberGenerator serialGenerator,
    IParamResolver paramResolver,
    IStockExecution stockExecution,
    IInventoryPostingKernel postingKernel,
    IBarcodePostingApplier barcodeApplier,
    IScanResolverService scanResolver,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IContainerService? containerService = null,
    IBackgroundLogQueue? logQueue = null,
    TimeProvider? timeProvider = null,
    IDataScopeContext? dataScopeContext = null) : IDocumentCommands
{
    private readonly Dictionary<string, IDocumentGate> _gatesByCode = gates
        .Where(g => !string.IsNullOrWhiteSpace(g.Code))
        .GroupBy(g => g.Code.Trim(), StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, IDocumentExtension> _extensionsByCode = extensions
        .Where(e => !string.IsNullOrWhiteSpace(e.Code))
        .GroupBy(e => e.Code.Trim(), StringComparer.OrdinalIgnoreCase)
        .ToDictionary(e => e.Key, e => e.Last(), StringComparer.OrdinalIgnoreCase);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<DocumentCommandResult> SaveAsync(DocumentSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Document);

        var def = registry.GetRequired(request.DocType);
        var (tenantId, orgId, userId) = ResolveActor();
        var cmdType = "doc:save";

        var preReplay = await TryReplayIdempotentAsync<DocumentCommandResult>(
            tenantId, userId, def.Code, cmdType, request.IdempotencyKey, request.BizDedupKey, ct);
        if (preReplay is not null)
        {
            return AsDuplicatedResult(preReplay);
        }

        var pendingLogs = new List<LogEntryBase>();
        DocumentCommandResult result = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await TryReplayIdempotentAsync<DocumentCommandResult>(
                tenantId, userId, def.Code, cmdType, request.IdempotencyKey, request.BizDedupKey, ct);
            if (lockedReplay is not null)
            {
                result = AsDuplicatedResult(lockedReplay);
                return;
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var paramSnapshot = await TryCreateParamSnapshotAsync(ct);
            var doc = request.Document;
            var isUpdate = doc.Id > 0;
            var warnings = new List<string>();
            var expectedVersion = request.ExpectedVersion ?? doc.Version;

            if (isUpdate)
            {
                await repository.LockHeaderAsync(def, doc.Id, ct);
                var existing = await repository.GetByIdAsync(def, doc.Id, tenantId, ct)
                    ?? throw new BizException("单据不存在", 404, 404);

                if (existing.Version != expectedVersion)
                {
                    throw new BizException("单据已被他人修改，请刷新后重试", 409, 409);
                }

                await EnsureNotHeldAsync(def.Code, existing.Id, tenantId, ct);

                if (def.States.TryGetRule(DocAction.Save, out var saveRule))
                {
                    if (!saveRule.Enabled || !saveRule.AllowedFromStatuses.Contains(existing.DocStatus))
                    {
                        throw new BizException($"单据「{existing.DocNo}」当前状态不允许修改", 422, 422);
                    }
                }
                else if (existing.DocStatus != DocStatuses.Draft)
                {
                    throw new BizException($"单据「{existing.DocNo}」当前状态不允许修改", 422, 422);
                }

                doc.DocType = def.Code;
                if (string.IsNullOrWhiteSpace(doc.DocNo))
                {
                    doc.DocNo = existing.DocNo;
                }
                doc.DocStatus = existing.DocStatus;
                doc.ConfirmedBy = existing.ConfirmedBy;
                doc.ConfirmedAt = existing.ConfirmedAt;
                doc.AuditedBy = existing.AuditedBy;
                doc.AuditedAt = existing.AuditedAt;
                doc.ClosedBy = existing.ClosedBy;
                doc.ClosedAt = existing.ClosedAt;
                doc.PostingId = existing.PostingId;
                doc.ReversedPostingId = existing.ReversedPostingId;
                doc.CreatedBy = existing.CreatedBy;
                doc.CreatedAt = existing.CreatedAt;
                doc.OrgId = existing.OrgId;
                doc.TenantId = existing.TenantId;
            }
            else
            {
                doc.Id = SnowFlakeSingle.Instance.NextId();
                doc.TenantId = tenantId;
                doc.OrgId = orgId;
                doc.DocType = def.Code;
                doc.DocStatus = DocStatuses.Draft;
                doc.Progress = DocProgresses.NotStarted;
                doc.Version = 1;

                if (string.IsNullOrWhiteSpace(doc.DocNo))
                {
                    var ruleCode = string.IsNullOrWhiteSpace(def.NumberRule) ? $"doc_{def.Code}" : def.NumberRule.Trim();
                    var fallbackPattern = string.IsNullOrWhiteSpace(def.DefaultNumberPattern)
                        ? $"{def.Code.ToUpperInvariant()}-{{yyyyMMdd}}-{{seq:4}}"
                        : def.DefaultNumberPattern.Trim();

                    doc.DocNo = await serialGenerator.NextAsync(
                        tenantId,
                        ruleCode,
                        (candidate, token) => repository.ExistsDocNoAsync(def, tenantId, candidate, token),
                        fallbackPattern,
                        ct);
                }
                else
                {
                    doc.DocNo = doc.DocNo.Trim();
                }
            }

            NormalizeAggregateChildren(doc);
            EnsureWarehouseAccess(def, doc, DocAction.Save);
            RecalculateDerivedAmounts(def, doc);
            doc.RecalculateProgress(def.SupportsProgress);

            await EvaluateGatesAsync(def, doc, DocGateStage.Save, DocAction.Save, paramSnapshot, tenantId, userId, warnings, ct: ct);

            var extCtx = CreateExtensionContext(def, doc, DocAction.Save, tenantId, orgId, userId, paramSnapshot);
            await RunExtensionsBeforeSaveAsync(def, extCtx, ct);

            if (isUpdate)
            {
                await repository.UpdateAsync(def, doc, expectedVersion, tenantId, userId, now, ct);
            }
            else
            {
                await repository.InsertAsync(def, doc, tenantId, orgId, userId, now, ct);
            }

            var autoAudited = false;
            if (await ShouldAutoAuditAsync(def, doc, paramSnapshot, ct))
            {
                doc.AutoAudit = true;
                autoAudited = await ExecuteAutoAuditPipelineAsync(
                    def, doc, tenantId, orgId, userId, now, paramSnapshot, warnings, extCtx, ct);
            }

            await RunExtensionsAfterSaveAsync(def, extCtx, ct);
            warnings.AddRange(extCtx.Warnings);

            result = new DocumentCommandResult
            {
                Document = doc,
                Duplicated = false,
                AutoAudited = autoAudited,
                PostingId = doc.PostingId,
                ReversedPostingId = doc.ReversedPostingId,
                Warnings = warnings.Distinct(StringComparer.Ordinal).ToList()
            };

            await SaveIdempotentSnapshotAsync(
                tenantId, userId, def.Code, cmdType, request.IdempotencyKey, request.BizDedupKey, result, now, ct);

            pendingLogs.Add(new OpLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                Module = $"单据/{def.Code}",
                Action = isUpdate ? "修改保存" : "新建保存",
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });
            pendingLogs.Add(new DiffLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                TableName = def.Tables.HeaderTable,
                PrimaryKey = doc.Id.ToString(CultureInfo.InvariantCulture),
                DiffType = isUpdate ? "Update" : "Insert",
                AfterJson = JsonSerializer.Serialize(new { doc.DocNo, doc.DocStatus, doc.Progress, autoAudited }, AdminJsonOptions.Default),
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });
        }, ct);

        FlushLogs(pendingLogs);
        return result;
    }

    public async Task<DocumentCommandResult> ExecuteActionAsync(DocumentActionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Action == DocAction.Save)
        {
            throw new BizException("保存单据请调用 SaveAsync", 400, 400);
        }

        var def = registry.GetRequired(request.DocType);
        var (tenantId, orgId, userId) = ResolveActor();
        var cmdType = $"doc:action:{request.Action}";

        var preReplay = await TryReplayIdempotentAsync<DocumentCommandResult>(
            tenantId, userId, def.Code, cmdType, request.IdempotencyKey, request.BizDedupKey, ct);
        if (preReplay is not null)
        {
            return AsDuplicatedResult(preReplay);
        }

        var pendingLogs = new List<LogEntryBase>();
        DocumentCommandResult result = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await TryReplayIdempotentAsync<DocumentCommandResult>(
                tenantId, userId, def.Code, cmdType, request.IdempotencyKey, request.BizDedupKey, ct);
            if (lockedReplay is not null)
            {
                result = AsDuplicatedResult(lockedReplay);
                return;
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            await repository.LockHeaderAsync(def, request.DocumentId, ct);

            var doc = await repository.GetByIdAsync(def, request.DocumentId, tenantId, ct)
                ?? throw new BizException("单据不存在", 404, 404);

            if (request.ExpectedVersion.HasValue && doc.Version != request.ExpectedVersion.Value)
            {
                throw new BizException("单据已被他人修改，请刷新后重试", 409, 409);
            }

            if (!def.States.TryGetRule(request.Action, out var rule) || !rule.Enabled)
            {
                throw new BizException($"单据类型「{def.Name}」不支持操作 '{request.Action}'", 422, 422);
            }

            if (rule.BlockedWhenHeld)
            {
                await EnsureNotHeldAsync(def.Code, doc.Id, tenantId, ct);
            }

            if (!rule.AllowedFromStatuses.Contains(doc.DocStatus))
            {
                throw new BizException($"单据「{doc.DocNo}」当前状态不允许执行 '{request.Action}'", 422, 422);
            }

            var effectiveOpinion = string.IsNullOrWhiteSpace(request.Opinion) ? request.Reason : request.Opinion;
            if (rule.RequireOpinion && string.IsNullOrWhiteSpace(effectiveOpinion))
            {
                throw new BizException($"执行操作 '{request.Action}' 必须填写意见或原因", 400, 400);
            }

            if (request.Action == DocAction.Reopen && def.SupportsProgress)
            {
                doc.RecalculateProgress(def.SupportsProgress);
                if (doc.Progress == DocProgresses.Completed)
                {
                    throw new BizException($"单据「{doc.DocNo}」下游已执行完毕，无需重开", 422, 422);
                }
            }

            var fromStatus = doc.DocStatus;
            var expectedVersion = doc.Version;
            var paramSnapshot = await TryCreateParamSnapshotAsync(ct);
            EnsureWarehouseAccess(def, doc, request.Action);
            if (request.Action == DocAction.Audit)
            {
                await EnsureSelfAuditAllowedAsync(doc, userId, paramSnapshot, ct);
            }

            var warnings = new List<string>();
            var payload = BuildGateActionPayload(request);
            var stage = MapActionToGateStage(request.Action);

            await EvaluateGatesAsync(def, doc, stage, request.Action, paramSnapshot, tenantId, userId, warnings, payload: payload, ct: ct);

            var extCtx = CreateExtensionContext(
                def, doc, request.Action, tenantId, orgId, userId, paramSnapshot,
                opinion: request.Opinion, reason: request.Reason, lineId: request.LineId, payload: request.Payload);
            await RunExtensionsBeforeActionAsync(def, extCtx, ct);

            var execSpec = def.Execution.TryGetValue(request.Action, out var configuredSpec)
                ? configuredSpec
                : null;

            object? actionData = null;
            if (execSpec is not null)
            {
                actionData = await DispatchExecutionAsync(
                    def, doc, request, execSpec, effectiveOpinion, tenantId, userId, now, extCtx, ct);
            }

            if (rule.RequireOpinion && request.Action != DocAction.RevokeLine)
            {
                await InsertOpinionAsync(tenantId, def.Code, doc.Id, request.Action.ToString(), effectiveOpinion!.Trim(), userId, now, ct);
            }

            doc.RecalculateProgress(def.SupportsProgress);
            doc.ApplyStatusTransition(request.Action, rule.TargetStatus, userId, now);

            if (execSpec?.AutoCloseOnComplete == true
                && doc.Progress == DocProgresses.Completed
                && doc.DocStatus == DocStatuses.Audited)
            {
                doc.ApplyStatusTransition(DocAction.Close, DocStatuses.Closed, userId, now);
            }

            await repository.UpdateExecutionStateAsync(def, doc, expectedVersion, tenantId, userId, now, ct);

            await RunExtensionsAfterActionAsync(def, extCtx, ct);
            warnings.AddRange(extCtx.Warnings);

            result = new DocumentCommandResult
            {
                Document = doc,
                Duplicated = false,
                AutoAudited = false,
                PostingId = doc.PostingId,
                ReversedPostingId = doc.ReversedPostingId,
                Warnings = warnings.Distinct(StringComparer.Ordinal).ToList(),
                Data = actionData
            };

            await SaveIdempotentSnapshotAsync(
                tenantId, userId, def.Code, cmdType, request.IdempotencyKey, request.BizDedupKey, result, now, ct);

            pendingLogs.Add(new OpLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                Module = $"单据/{def.Code}",
                Action = $"执行动作:{request.Action}",
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });
            pendingLogs.Add(new DiffLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                TableName = def.Tables.HeaderTable,
                PrimaryKey = doc.Id.ToString(CultureInfo.InvariantCulture),
                DiffType = $"Action:{request.Action}",
                BeforeJson = JsonSerializer.Serialize(new { docStatus = fromStatus }, AdminJsonOptions.Default),
                AfterJson = JsonSerializer.Serialize(new { doc.DocStatus, doc.Progress, doc.PostingId, doc.ReversedPostingId }, AdminJsonOptions.Default),
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });
        }, ct);

        FlushLogs(pendingLogs);
        return result;
    }

    public async Task<DocumentScanResult> ScanAsync(DocumentScanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ScanValue))
        {
            throw new BizException("扫码内容不能为空", 400, 400);
        }

        var def = registry.GetRequired(request.DocType);
        var (tenantId, _, userId) = ResolveActor();

        DocumentAggregate doc;
        if (request.Document is not null)
        {
            doc = request.Document;
        }
        else if (request.DocumentId is > 0)
        {
            doc = await repository.GetByIdAsync(def, request.DocumentId.Value, tenantId, ct)
                ?? throw new BizException("单据不存在", 404, 404);
        }
        else
        {
            doc = new DocumentAggregate { DocType = def.Code };
        }

        EnsureWarehouseAccess(def, doc, DocAction.Save);

        var scanResult = await scanResolver.ResolveAsync(request.ScanValue.Trim(), ct);
        if (!scanResult.Matched)
        {
            throw new BizException($"未识别的条码或编码「{request.ScanValue.Trim()}」", 422, 422);
        }

        DocumentLine? targetLine = null;
        if (request.LineId is > 0)
        {
            targetLine = doc.Lines.FirstOrDefault(l => l.Id == request.LineId.Value)
                ?? throw new BizException($"目标明细行 {request.LineId.Value} 不存在", 404, 404);
        }
        else if (doc.Lines.Count > 0)
        {
            var scannedMatId = scanResult.Barcode?.MaterialId
                ?? scanResult.Material?.Id
                ?? scanResult.ExpandedBarcodes.FirstOrDefault()?.MaterialId;

            if (scannedMatId.HasValue)
            {
                targetLine = doc.Lines.FirstOrDefault(l => l.MaterialId == scannedMatId.Value);
            }

            if (targetLine is null && doc.Lines.Count == 1)
            {
                targetLine = doc.Lines[0];
            }
        }

        var paramSnapshot = await TryCreateParamSnapshotAsync(ct);
        var warnings = new List<string>();
        var scanBindings = def.Gates.Where(g => g.Stage == DocGateStage.Scan).ToList();

        if (scanBindings.Count > 0)
        {
            await EvaluateGatesAsync(
                def, doc, DocGateStage.Scan, action: null, paramSnapshot, tenantId, userId, warnings,
                scanResult: scanResult, targetLine: targetLine, ct: ct);
        }
        else if ((targetLine is not null || doc.Lines.Count > 0)
                 && _gatesByCode.TryGetValue(DocumentGateCodes.BarcodeMatchesLine, out var defaultScanGate))
        {
            var gateCtx = new DocumentGateContext
            {
                Definition = def,
                Document = doc,
                Stage = DocGateStage.Scan,
                TenantId = tenantId,
                UserId = userId,
                Db = db,
                ParamSnapshot = paramSnapshot,
                ScanResult = scanResult,
                TargetLine = targetLine
            };
            await defaultScanGate.EvaluateAsync(gateCtx, ct);
            warnings.AddRange(gateCtx.Warnings);
        }

        return new DocumentScanResult
        {
            ScanResult = scanResult,
            MatchedLineId = targetLine?.Id,
            Warnings = warnings.Distinct(StringComparer.Ordinal).ToList()
        };
    }

    public async Task<DocumentAggregate?> GetByIdAsync(string docType, long id, CancellationToken ct = default)
    {
        var def = registry.GetRequired(docType);
        var (tenantId, _, _) = ResolveActor();
        return await repository.GetByIdAsync(def, id, tenantId, ct);
    }

    public async Task DeleteAsync(string docType, long id, string? idempotencyKey = null, CancellationToken ct = default)
    {
        var def = registry.GetRequired(docType);
        var (tenantId, orgId, userId) = ResolveActor();
        var cmdType = "doc:delete";

        var preReplay = await TryReplayIdempotentAsync<object>(
            tenantId, userId, def.Code, cmdType, idempotencyKey, null, ct);
        if (preReplay is not null)
        {
            return;
        }

        var pendingLogs = new List<LogEntryBase>();
        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await TryReplayIdempotentAsync<object>(
                tenantId, userId, def.Code, cmdType, idempotencyKey, null, ct);
            if (lockedReplay is not null)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            await repository.LockHeaderAsync(def, id, ct);

            var doc = await repository.GetByIdAsync(def, id, tenantId, ct)
                ?? throw new BizException("单据不存在", 404, 404);

            EnsureWarehouseAccess(def, doc, DocAction.Delete);
            await EnsureNotHeldAsync(def.Code, doc.Id, tenantId, ct);

            var allowedStatuses = def.States.TryGetRule(DocAction.Delete, out var delRule)
                ? delRule.AllowedFromStatuses
                : [DocStatuses.Draft];

            if (!allowedStatuses.Contains(doc.DocStatus))
            {
                throw new BizException($"单据「{doc.DocNo}」当前状态不允许删除，仅待确认（草稿）状态可删除", 422, 422);
            }

            var paramSnapshot = await TryCreateParamSnapshotAsync(ct);

            var warnings = new List<string>();
            await EvaluateGatesAsync(def, doc, DocGateStage.Delete, DocAction.Delete, paramSnapshot, tenantId, userId, warnings, ct: ct);

            var extCtx = CreateExtensionContext(def, doc, DocAction.Delete, tenantId, orgId, userId, paramSnapshot);
            await RunExtensionsBeforeActionAsync(def, extCtx, ct);

            await repository.SoftDeleteAsync(def, id, tenantId, userId, now, ct);

            await RunExtensionsAfterActionAsync(def, extCtx, ct);

            await SaveIdempotentSnapshotAsync(
                tenantId, userId, def.Code, cmdType, idempotencyKey, null, new { deleted = true, id }, now, ct);

            pendingLogs.Add(new OpLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                Module = $"单据/{def.Code}",
                Action = "删除单据",
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });
        }, ct);

        FlushLogs(pendingLogs);
    }

    public async Task<LegacyRemediationSingleResult> RemediateLegacyUnpostedAsync(
        string docType,
        long documentId,
        CancellationToken ct = default)
    {
        var def = registry.GetRequired(docType);
        var (tenantId, orgId, userId) = ResolveActor();
        var pendingLogs = new List<LogEntryBase>();
        LegacyRemediationSingleResult outcome = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await repository.LockHeaderAsync(def, documentId, ct);
            var doc = await repository.GetByIdAsync(def, documentId, tenantId, ct);
            if (doc is null)
            {
                outcome = new LegacyRemediationSingleResult("skipped", string.Empty, null, "单据不存在或已删除，跳过补过账");
                return;
            }

            if (doc.DocStatus != DocStatuses.Audited || doc.Progress >= DocProgresses.Completed)
            {
                outcome = new LegacyRemediationSingleResult("skipped", doc.DocNo, doc.PostingId, "单据非已审核未执行状态，跳过补过账");
                return;
            }

            var activeIds = await CollectActivePostingIdsAsync(def.Code, doc, ct);
            var unreversedIds = await FilterUnreversedPostingsAsync(activeIds, ct);
            if (unreversedIds.Count > 0)
            {
                outcome = new LegacyRemediationSingleResult("skipped", doc.DocNo, unreversedIds[0], "已存在有效过账记录，跳过重复过账");
                return;
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var expectedVersion = doc.Version;
            var paramSnapshot = await TryCreateParamSnapshotAsync(ct);
            var actionReq = new DocumentActionRequest
            {
                DocType = def.Code,
                DocumentId = doc.Id,
                Action = DocAction.Audit,
                IdempotencyKey = $"legacy-remediate:{def.Code}:{doc.Id}",
                Opinion = "历史遗留已审未过账单据补过账"
            };

            var warnings = new List<string>();
            var extCtx = CreateExtensionContext(
                def, doc, DocAction.Audit, tenantId, doc.OrgId > 0 ? doc.OrgId : orgId, userId, paramSnapshot,
                opinion: actionReq.Opinion, reason: actionReq.Opinion);

            await RunExtensionsBeforeActionAsync(def, extCtx, ct);

            if (def.Execution.TryGetValue(DocAction.Audit, out var execSpec) && execSpec.PostingMode != DocPostingMode.None)
            {
                await DispatchExecutionAsync(
                    def, doc, actionReq, execSpec, actionReq.Opinion, tenantId, userId, now, extCtx, ct);
            }

            doc.RecalculateProgress(def.SupportsProgress);
            await repository.UpdateExecutionStateAsync(def, doc, expectedVersion, tenantId, userId, now, ct);
            await RunExtensionsAfterActionAsync(def, extCtx, ct);
            warnings.AddRange(extCtx.Warnings);

            pendingLogs.Add(new OpLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                Module = $"单据/{def.Code}",
                Action = "历史未过账补过账",
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });
            pendingLogs.Add(new DiffLogEntry
            {
                TenantId = tenantId,
                TraceId = TraceContext.CurrentTraceId,
                TableName = def.Tables.HeaderTable,
                PrimaryKey = doc.Id.ToString(CultureInfo.InvariantCulture),
                DiffType = "LegacyRemediate",
                AfterJson = JsonSerializer.Serialize(new { doc.DocStatus, doc.Progress, doc.PostingId }, AdminJsonOptions.Default),
                OperatorId = userId,
                OperatorAccount = currentUser.Account,
                CreatedAt = now
            });

            outcome = new LegacyRemediationSingleResult("remediated", doc.DocNo, doc.PostingId, "补过账成功");
        }, ct);

        FlushLogs(pendingLogs);
        return outcome;
    }

    // ==================== 内部自动审核与执行分发 ====================

    private async Task<bool> ExecuteAutoAuditPipelineAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        IParamSnapshot? paramSnapshot,
        List<string> warnings,
        DocumentExtensionContext saveExtCtx,
        CancellationToken ct)
    {
        if (def.AuditMode == DocAuditMode.ConfirmAudit
            && doc.DocStatus == DocStatuses.Draft
            && def.States.TryGetRule(DocAction.Confirm, out var confirmRule)
            && confirmRule.Enabled
            && confirmRule.AllowedFromStatuses.Contains(doc.DocStatus))
        {
            await EvaluateGatesAsync(def, doc, DocGateStage.Confirm, DocAction.Confirm, paramSnapshot, tenantId, userId, warnings, ct: ct);
            var confirmCtx = CreateExtensionContext(def, doc, DocAction.Confirm, tenantId, orgId, userId, paramSnapshot);
            await RunExtensionsBeforeActionAsync(def, confirmCtx, ct);
            doc.ApplyStatusTransition(DocAction.Confirm, confirmRule.TargetStatus ?? DocStatuses.Confirmed, userId, now);
            if (def.Execution.TryGetValue(DocAction.Confirm, out var confirmExec) && confirmExec.PostingMode != DocPostingMode.None)
            {
                await DispatchExecutionAsync(
                    def,
                    doc,
                    new DocumentActionRequest { DocType = def.Code, DocumentId = doc.Id, Action = DocAction.Confirm },
                    confirmExec,
                    null,
                    tenantId,
                    userId,
                    now,
                    confirmCtx,
                    ct);
            }
            await RunExtensionsAfterActionAsync(def, confirmCtx, ct);
            warnings.AddRange(confirmCtx.Warnings);
        }

        if (!def.States.TryGetRule(DocAction.Audit, out var auditRule)
            || !auditRule.Enabled
            || !auditRule.AllowedFromStatuses.Contains(doc.DocStatus))
        {
            return false;
        }

        // 决策 #88：保存即审核（auto_audit）豁免禁自审，仅手工审核路径校验禁止自审
        await EvaluateGatesAsync(def, doc, DocGateStage.Audit, DocAction.Audit, paramSnapshot, tenantId, userId, warnings, ct: ct);

        var auditCtx = CreateExtensionContext(def, doc, DocAction.Audit, tenantId, orgId, userId, paramSnapshot);
        await RunExtensionsBeforeActionAsync(def, auditCtx, ct);

        doc.ApplyStatusTransition(DocAction.Audit, auditRule.TargetStatus ?? DocStatuses.Audited, userId, now);

        if (def.Execution.TryGetValue(DocAction.Audit, out var auditExec) && auditExec.PostingMode != DocPostingMode.None)
        {
            await DispatchExecutionAsync(
                def,
                doc,
                new DocumentActionRequest { DocType = def.Code, DocumentId = doc.Id, Action = DocAction.Audit },
                auditExec,
                null,
                tenantId,
                userId,
                now,
                auditCtx,
                ct);
        }

        await RunExtensionsAfterActionAsync(def, auditCtx, ct);
        warnings.AddRange(auditCtx.Warnings);

        if (def.Execution.TryGetValue(DocAction.Execute, out var autoExecSpec)
            && autoExecSpec.SupportsAutoAudit
            && autoExecSpec.PostingMode != DocPostingMode.None)
        {
            await EvaluateGatesAsync(def, doc, DocGateStage.Execute, DocAction.Execute, paramSnapshot, tenantId, userId, warnings, ct: ct);
            var execCtx = CreateExtensionContext(def, doc, DocAction.Execute, tenantId, orgId, userId, paramSnapshot);
            await RunExtensionsBeforeActionAsync(def, execCtx, ct);

            await DispatchExecutionAsync(
                def,
                doc,
                new DocumentActionRequest { DocType = def.Code, DocumentId = doc.Id, Action = DocAction.Execute },
                autoExecSpec,
                null,
                tenantId,
                userId,
                now,
                execCtx,
                ct);

            doc.RecalculateProgress(def.SupportsProgress);
            if (autoExecSpec.AutoCloseOnComplete && doc.Progress == DocProgresses.Completed && doc.DocStatus == DocStatuses.Audited)
            {
                doc.ApplyStatusTransition(DocAction.Close, DocStatuses.Closed, userId, now);
            }

            await RunExtensionsAfterActionAsync(def, execCtx, ct);
            warnings.AddRange(execCtx.Warnings);
            saveExtCtx.PostingResult = execCtx.PostingResult;
            saveExtCtx.StockResult = execCtx.StockResult;
        }
        else
        {
            doc.RecalculateProgress(def.SupportsProgress);
            saveExtCtx.PostingResult = auditCtx.PostingResult;
            saveExtCtx.StockResult = auditCtx.StockResult;
        }

        await repository.UpdateExecutionStateAsync(def, doc, doc.Version, tenantId, userId, now, ct);
        return true;
    }

    private async Task<object?> DispatchExecutionAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        ExecutionSpec execSpec,
        string? opinion,
        long tenantId,
        long userId,
        DateTime now,
        DocumentExtensionContext extCtx,
        CancellationToken ct)
    {
        if (execSpec.ReverseOnAction)
        {
            return await ExecuteReversalAsync(def, doc, request, opinion, tenantId, userId, now, extCtx, ct);
        }

        return execSpec.PostingMode switch
        {
            DocPostingMode.None => null,
            DocPostingMode.StockInbound => await ExecuteStockInboundAsync(def, doc, request, execSpec, opinion, extCtx, ct),
            DocPostingMode.StockOutbound => await ExecuteStockOutboundAsync(def, doc, request, execSpec, opinion, extCtx, ct),
            DocPostingMode.StockMove => await ExecuteStockMoveAsync(def, doc, request, execSpec, opinion, extCtx, ct),
            DocPostingMode.StockTransitOut => await ExecuteKernelCommandBatchAsync(def, doc, request, execSpec, opinion, extCtx, tenantId, ct),
            DocPostingMode.StockTransitIn => await ExecuteKernelCommandBatchAsync(def, doc, request, execSpec, opinion, extCtx, tenantId, ct),
            DocPostingMode.LockOnly => await ExecuteKernelCommandBatchAsync(def, doc, request, execSpec, opinion, extCtx, tenantId, ct),
            DocPostingMode.UnlockOnly => await ExecuteKernelCommandBatchAsync(def, doc, request, execSpec, opinion, extCtx, tenantId, ct),
            DocPostingMode.BarcodeOnly => await ExecuteBarcodeOnlyAsync(def, doc, request, execSpec, opinion, ct),
            _ => throw new BizException($"不支持的过账模式 '{execSpec.PostingMode}'", 422, 422)
        };
    }

    private async Task<StockExecutionResult> ExecuteStockInboundAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        ExecutionSpec execSpec,
        string? opinion,
        DocumentExtensionContext extCtx,
        CancellationToken ct)
    {
        var targets = SelectExecutableLines(doc, request);
        var reqLines = new List<StockInboundLine>(targets.Count);

        foreach (var (line, qty) in targets)
        {
            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var locId = line.LocationId ?? 0;
            if (whId <= 0 || locId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行入库执行必须指定仓库与库位", 422, 422);
            }

            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            reqLines.Add(new StockInboundLine
            {
                MaterialId = line.MaterialId,
                WarehouseId = whId,
                LocationId = locId,
                Qty = qty,
                UomId = line.UomId,
                LotNo = line.LotNo,
                LockReason = execSpec.LockReason,
                DetailReason = execSpec.DetailReason ?? opinion,
                QualityStatus = execSpec.BarcodeQualityStatus,
                Barcodes = BuildSpecsFromDocBarcodes(lineBarcodes),
                BarcodeCodes = BuildCodesFromDocBarcodes(lineBarcodes),
                ContainerCodes = BuildContainersFromDocBarcodes(lineBarcodes),
                SourceLineId = line.Id,
                ProduceDate = ReadExtraDateTime(line.ExtraFields, "produce_date", "production_date"),
                ExpireDate = ReadExtraDateTime(line.ExtraFields, "expire_date", "expiry_date"),
                Remark = line.Remark ?? doc.Remark
            });
        }

        var res = await stockExecution.InboundAsync(new StockInboundRequest
        {
            IdempotencyKey = BuildExecutionIdempotencyKey(def.Code, doc.Id, request),
            SourcePage = def.Code,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = request.Action.ToString().ToLowerInvariant(),
            ChangeType = execSpec.ChangeType ?? InventoryChangeTypes.OtherInbound,
            AllowedStocktakeId = request.AllowedStocktakeId,
            Remark = opinion ?? doc.Remark,
            Lines = reqLines
        }, ct);

        ApplyStockResultToDocument(doc, targets, res, execSpec.BarcodeAction ?? BarcodePostingActions.Putaway);
        extCtx.StockResult = res;
        return res;
    }

    private async Task<StockExecutionResult> ExecuteStockOutboundAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        ExecutionSpec execSpec,
        string? opinion,
        DocumentExtensionContext extCtx,
        CancellationToken ct)
    {
        var targets = SelectExecutableLines(doc, request);
        var reqLines = new List<StockOutboundLine>(targets.Count);
        var changeType = execSpec.ChangeType ?? InventoryChangeTypes.SalesOutbound;
        var isScrap = string.Equals(changeType, InventoryChangeTypes.ScrapOutbound, StringComparison.OrdinalIgnoreCase);

        foreach (var (line, qty) in targets)
        {
            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            reqLines.Add(new StockOutboundLine
            {
                MaterialId = line.MaterialId,
                WarehouseId = line.WarehouseId ?? doc.WarehouseId,
                LocationId = line.LocationId,
                Qty = qty,
                UomId = line.UomId,
                LotNo = line.LotNo,
                FromLockReasons = execSpec.AllowedLockReasons?.ToList(),
                IsScrap = isScrap,
                Barcodes = BuildSpecsFromDocBarcodes(lineBarcodes),
                BarcodeCodes = BuildCodesFromDocBarcodes(lineBarcodes),
                ContainerCodes = BuildContainersFromDocBarcodes(lineBarcodes),
                SourceLineId = line.Id,
                AllowFifoOverride = request.AllowFifoOverride,
                OverrideReason = request.OverrideReason,
                AuthorizedByUserId = request.AuthorizedByUserId,
                Remark = line.Remark ?? doc.Remark
            });
        }

        var res = await stockExecution.OutboundAsync(new StockOutboundRequest
        {
            IdempotencyKey = BuildExecutionIdempotencyKey(def.Code, doc.Id, request),
            SourcePage = def.Code,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = request.Action.ToString().ToLowerInvariant(),
            ChangeType = changeType,
            AllowedStocktakeId = request.AllowedStocktakeId,
            Remark = opinion ?? doc.Remark,
            Lines = reqLines
        }, ct);

        ApplyStockResultToDocument(doc, targets, res, execSpec.BarcodeAction ?? BarcodePostingActions.Issue);
        extCtx.StockResult = res;
        return res;
    }

    private async Task<StockExecutionResult> ExecuteStockMoveAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        ExecutionSpec execSpec,
        string? opinion,
        DocumentExtensionContext extCtx,
        CancellationToken ct)
    {
        var targets = SelectExecutableLines(doc, request);
        var reqLines = new List<StockMoveLine>(targets.Count);

        foreach (var (line, qty) in targets)
        {
            var fromWh = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var fromLoc = line.LocationId ?? 0;
            var toWh = line.ToWarehouseId ?? doc.ToWarehouseId ?? fromWh;
            if (fromWh <= 0 || fromLoc <= 0 || !line.ToLocationId.HasValue || line.ToLocationId.Value <= 0)
            {
                throw new BizException($"第 {line.Sort} 行移库执行必须指定来源与目标仓库库位", 422, 422);
            }

            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            reqLines.Add(new StockMoveLine
            {
                MaterialId = line.MaterialId,
                FromWarehouseId = fromWh,
                FromLocationId = fromLoc,
                ToWarehouseId = toWh,
                ToLocationId = line.ToLocationId,
                Qty = qty,
                UomId = line.UomId,
                LotNo = line.LotNo,
                QualityStatus = execSpec.BarcodeQualityStatus,
                Barcodes = BuildSpecsFromDocBarcodes(lineBarcodes),
                BarcodeCodes = BuildCodesFromDocBarcodes(lineBarcodes),
                ContainerCodes = BuildContainersFromDocBarcodes(lineBarcodes),
                SourceLineId = line.Id,
                ProduceDate = ReadExtraDateTime(line.ExtraFields, "produce_date", "production_date"),
                ExpireDate = ReadExtraDateTime(line.ExtraFields, "expire_date", "expiry_date"),
                Remark = line.Remark ?? doc.Remark
            });
        }

        var res = await stockExecution.MoveAsync(new StockMoveRequest
        {
            IdempotencyKey = BuildExecutionIdempotencyKey(def.Code, doc.Id, request),
            SourcePage = def.Code,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = request.Action.ToString().ToLowerInvariant(),
            MoveKind = StockMoveKinds.Move,
            ChangeType = execSpec.ChangeType ?? InventoryChangeTypes.MoveOut,
            AllowedStocktakeId = request.AllowedStocktakeId,
            Remark = opinion ?? doc.Remark,
            Lines = reqLines
        }, ct);

        ApplyStockResultToDocument(doc, targets, res, execSpec.BarcodeAction ?? BarcodePostingActions.Move);
        extCtx.StockResult = res;
        return res;
    }

    private async Task<PostingBatchResult> ExecuteKernelCommandBatchAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        ExecutionSpec execSpec,
        string? opinion,
        DocumentExtensionContext extCtx,
        long tenantId,
        CancellationToken ct)
    {
        var targets = SelectExecutableLines(doc, request);
        var commands = new List<PostingCommand>(targets.Count);

        foreach (var (line, qty) in targets)
        {
            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            var specs = await ResolveBarcodeSpecsAsync(tenantId, lineBarcodes, ct);
            var lot = InventoryLotHelper.NormalizeLotNo(line.LotNo);

            switch (execSpec.PostingMode)
            {
                case DocPostingMode.StockTransitOut:
                {
                    var fromWh = line.WarehouseId ?? doc.WarehouseId ?? 0;
                    var fromLoc = line.LocationId ?? 0;
                    var toWh = line.ToWarehouseId ?? doc.ToWarehouseId ?? 0;
                    if (fromWh <= 0 || fromLoc <= 0 || toWh <= 0)
                    {
                        throw new BizException($"第 {line.Sort} 行调拨调出必须指定调出仓位和调入仓库", 422, 422);
                    }

                    commands.Add(PostingCommand.TransitOut(
                        new InventoryDimensionKey(line.MaterialId, fromWh, fromLoc, lot),
                        toWh,
                        qty,
                        execSpec.ChangeType ?? InventoryChangeTypes.TransferOut,
                        specs.Count > 0 ? specs : null,
                        line.Id,
                        execSpec.DetailReason ?? opinion ?? line.Remark));
                    break;
                }

                case DocPostingMode.StockTransitIn:
                {
                    var toWh = line.ToWarehouseId ?? doc.ToWarehouseId ?? line.WarehouseId ?? doc.WarehouseId ?? 0;
                    var toLoc = line.ToLocationId ?? line.LocationId ?? 0;
                    if (toWh <= 0 || toLoc <= 0)
                    {
                        throw new BizException($"第 {line.Sort} 行调拨调入必须指定目标仓库和库位", 422, 422);
                    }

                    commands.Add(PostingCommand.TransitIn(
                        new InventoryDimensionKey(line.MaterialId, toWh, toLoc, lot),
                        qty,
                        line.InTransitId,
                        execSpec.ChangeType ?? InventoryChangeTypes.TransferIn,
                        specs.Count > 0 ? specs : null,
                        line.Id,
                        execSpec.BarcodeQualityStatus,
                        execSpec.DetailReason ?? opinion ?? line.Remark));
                    break;
                }

                case DocPostingMode.LockOnly:
                {
                    var wh = line.WarehouseId ?? doc.WarehouseId ?? 0;
                    var loc = line.LocationId ?? 0;
                    if (wh <= 0 || loc <= 0)
                    {
                        throw new BizException($"第 {line.Sort} 行锁定库存必须指定仓库和库位", 422, 422);
                    }

                    commands.Add(PostingCommand.Lock(
                        new InventoryDimensionKey(line.MaterialId, wh, loc, lot),
                        qty,
                        execSpec.LockReason ?? InventoryLockReasons.Other,
                        execSpec.DetailReason ?? opinion ?? line.Remark,
                        specs.Count > 0 ? specs : null,
                        execSpec.BarcodeQualityStatus,
                        line.Remark ?? doc.Remark));
                    break;
                }

                case DocPostingMode.UnlockOnly:
                {
                    var wh = line.WarehouseId ?? doc.WarehouseId ?? 0;
                    var loc = line.LocationId ?? 0;
                    if (wh <= 0 || loc <= 0)
                    {
                        throw new BizException($"第 {line.Sort} 行解锁库存必须指定仓库和库位", 422, 422);
                    }

                    commands.Add(PostingCommand.Unlock(
                        new InventoryDimensionKey(line.MaterialId, wh, loc, lot),
                        qty,
                        lockId: null,
                        execSpec.LockReason,
                        execSpec.DetailReason ?? opinion ?? line.Remark,
                        specs.Count > 0 ? specs : null,
                        execSpec.BarcodeQualityStatus,
                        line.Remark ?? doc.Remark));
                    break;
                }
            }
        }

        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = BuildExecutionIdempotencyKey(def.Code, doc.Id, request),
            SourcePage = def.Code,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = request.Action.ToString().ToLowerInvariant(),
            AllowedStocktakeId = request.AllowedStocktakeId,
            Remark = opinion ?? doc.Remark,
            Commands = commands
        }, ct);

        doc.PostingId = batchResult.PostingId;
        doc.ReversedPostingId = null;

        for (var i = 0; i < targets.Count; i++)
        {
            var (line, qty) = targets[i];
            line.ExecutedQty += qty;
            line.PostingId = batchResult.PostingId;
            if (i < batchResult.CommandResults.Count)
            {
                var cmdRes = batchResult.CommandResults[i];
                if (cmdRes.InTransitId.HasValue)
                {
                    line.InTransitId = cmdRes.InTransitId.Value;
                }
                SyncBarcodeResults(doc, line.Id, cmdRes.BarcodeResults, execSpec.BarcodeAction);
            }
        }

        extCtx.PostingResult = batchResult;
        return batchResult;
    }

    private async Task<IReadOnlyList<BarcodePostingResult>> ExecuteBarcodeOnlyAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        ExecutionSpec execSpec,
        string? opinion,
        CancellationToken ct)
    {
        var targets = SelectExecutableLines(doc, request);
        var barcodeAction = string.IsNullOrWhiteSpace(execSpec.BarcodeAction)
            ? BarcodePostingActions.Receive
            : execSpec.BarcodeAction.Trim().ToLowerInvariant();

        var commands = new List<BarcodePostingCommand>();
        var matchedRecords = new List<DocumentBarcodeRecord>();

        foreach (var (line, qty) in targets)
        {
            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            foreach (var bcRec in lineBarcodes)
            {
                var bcId = await ResolveSingleBarcodeIdAsync(bcRec, ct);
                if (bcId is > 0)
                {
                    commands.Add(new BarcodePostingCommand(
                        bcId.Value,
                        barcodeAction,
                        def.Code,
                        doc.Id,
                        doc.DocNo,
                        bcRec.Qty > 0m ? bcRec.Qty : null,
                        bcRec.WarehouseId ?? line.WarehouseId ?? doc.WarehouseId,
                        bcRec.LocationId ?? line.LocationId,
                        bcRec.ContainerId,
                        execSpec.BarcodeQualityStatus,
                        Remark: opinion ?? bcRec.Remark ?? doc.Remark));
                    matchedRecords.Add(bcRec);
                }
            }

            line.ExecutedQty += qty;
            if (string.Equals(barcodeAction, BarcodePostingActions.Receive, StringComparison.OrdinalIgnoreCase))
            {
                line.ReceivedQty += qty;
            }
        }

        if (commands.Count == 0)
        {
            return [];
        }

        var results = await barcodeApplier.ApplyBatchAsync(commands, ct);
        for (var i = 0; i < matchedRecords.Count && i < results.Count; i++)
        {
            var rec = matchedRecords[i];
            var res = results[i];
            rec.BarcodeId ??= res.BarcodeId;
            if (string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                rec.BarcodeCode = res.Code;
            }
            rec.Action = barcodeAction;
            rec.IsReversed = false;
            rec.Progress = DocProgresses.Completed;
        }

        return results;
    }

    private async Task<object?> ExecuteReversalAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        string? opinion,
        long tenantId,
        long userId,
        DateTime now,
        DocumentExtensionContext extCtx,
        CancellationToken ct)
    {
        if (request.Action == DocAction.RevokeLine)
        {
            return await ExecuteRevokeLineInternalAsync(def, doc, request, opinion!, tenantId, userId, now, extCtx, ct);
        }

        var postingIds = await CollectActivePostingIdsAsync(def.Code, doc, ct);
        if (postingIds.Count > 0)
        {
            var unreversedIds = await FilterUnreversedPostingsAsync(postingIds, ct);
            if (unreversedIds.Count == 0 && request.Action == DocAction.Unexecute)
            {
                throw new BizException($"单据「{doc.DocNo}」过账记录已冲销，不能重复反执行", 422, 422);
            }

            if (unreversedIds.Count > 0)
            {
                var reverseCommands = unreversedIds
                    .Select(pid => PostingCommand.Reverse(pid, opinion ?? $"单据 {doc.DocNo} 执行 {request.Action}"))
                    .ToList();

                var revBatch = await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = BuildExecutionIdempotencyKey(def.Code, doc.Id, request),
                    SourcePage = def.Code,
                    SourceId = doc.Id,
                    SourceNo = doc.DocNo,
                    Action = "reverse",
                    AllowedStocktakeId = request.AllowedStocktakeId,
                    Remark = opinion ?? doc.Remark,
                    Commands = reverseCommands
                }, ct);

                doc.ReversedPostingId = revBatch.PostingId;
                extCtx.PostingResult = revBatch;
            }

            foreach (var line in doc.Lines)
            {
                line.ExecutedQty = 0m;
            }
            foreach (var bc in doc.Barcodes.Where(b => !b.IsReversed))
            {
                bc.IsReversed = true;
                bc.Action = BarcodePostingActions.Reverse;
            }

            return doc.ReversedPostingId;
        }

        // 无库存过账但存在已执行的条码记录（BarcodeOnly 模式）
        var activeDocBarcodes = doc.Barcodes.Where(b => !b.IsReversed && !string.IsNullOrWhiteSpace(b.Action)).ToList();
        if (activeDocBarcodes.Count > 0)
        {
            await ReverseBarcodeRecordsOnlyAsync(def, doc, activeDocBarcodes, opinion, ct);
            foreach (var line in doc.Lines)
            {
                line.ExecutedQty = 0m;
                line.ReceivedQty = 0m;
            }
            return new { reversedBarcodes = activeDocBarcodes.Count };
        }

        if (request.Action == DocAction.Unexecute)
        {
            throw new BizException($"单据「{doc.DocNo}」尚未执行过账，无法反执行", 422, 422);
        }

        return null;
    }

    private async Task<object> ExecuteRevokeLineInternalAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocumentActionRequest request,
        string reason,
        long tenantId,
        long userId,
        DateTime now,
        DocumentExtensionContext extCtx,
        CancellationToken ct)
    {
        if (request.LineId is not > 0)
        {
            throw new BizException("撤销明细必须指定目标明细行 ID", 400, 400);
        }

        var line = doc.Lines.FirstOrDefault(l => l.Id == request.LineId.Value)
            ?? throw new BizException($"目标明细行 {request.LineId.Value} 不存在", 404, 404);

        if (db.DbMaintenance.IsAnyTable("lc_revoke_log", false))
        {
            var alreadyRevoked = await db.Queryable<LcRevokeLog>()
                .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.PageCode == def.Code
                            && r.RecordId == doc.Id && r.LineId == line.Id, ct);
            if (alreadyRevoked)
            {
                throw new BizException("该明细行已被撤销，不可重复撤销", 422, 422);
            }
        }

        var linePostingId = line.PostingId ?? doc.PostingId;
        var reversalDetails = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["lineId"] = line.Id,
            ["executedQty"] = line.ExecutedQty
        };

        if (linePostingId is > 0)
        {
            var unreversed = await FilterUnreversedPostingsAsync([linePostingId.Value], ct);
            if (unreversed.Count == 0)
            {
                throw new BizException("该明细行关联的过账记录已被冲销，不可重复撤销", 422, 422);
            }

            var revBatch = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = BuildExecutionIdempotencyKey(def.Code, doc.Id, request),
                SourcePage = def.Code,
                SourceId = doc.Id,
                SourceLineId = line.Id,
                SourceNo = doc.DocNo,
                Action = "reverse",
                AllowedStocktakeId = request.AllowedStocktakeId,
                Remark = reason.Trim(),
                Commands = [PostingCommand.Reverse(linePostingId.Value, reason.Trim())]
            }, ct);

            doc.ReversedPostingId = revBatch.PostingId;
            extCtx.PostingResult = revBatch;
            reversalDetails["reversedPostingId"] = revBatch.PostingId;
        }
        else
        {
            var lineBarcodes = doc.GetBarcodesForLine(line.Id)
                .Where(b => !string.IsNullOrWhiteSpace(b.Action))
                .ToList();

            if (lineBarcodes.Count == 0 && line.ExecutedQty <= 0m)
            {
                throw new BizException("该明细行尚未执行过账，无法撤销", 422, 422);
            }

            if (lineBarcodes.Count > 0)
            {
                await ReverseBarcodeRecordsOnlyAsync(def, doc, lineBarcodes, reason, ct);
            }
        }

        line.ExecutedQty = 0m;
        line.ReceivedQty = 0m;
        line.PostingId = null;

        foreach (var bc in doc.Barcodes.Where(b => b.LineId == line.Id && !b.IsReversed))
        {
            bc.IsReversed = true;
            bc.Action = BarcodePostingActions.Reverse;
        }

        if (db.DbMaintenance.IsAnyTable("lc_revoke_log", false))
        {
            await db.Insertable(new LcRevokeLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                PageCode = def.Code,
                RecordId = doc.Id,
                DetailCode = def.Tables.LineTable,
                LineId = line.Id,
                Reason = reason.Trim(),
                ReversalJson = JsonSerializer.Serialize(reversalDetails, AdminJsonOptions.Default),
                OperatorId = userId,
                At = now
            }).ExecuteCommandAsync(ct);
        }

        return reversalDetails;
    }

    private async Task ReverseBarcodeRecordsOnlyAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        List<DocumentBarcodeRecord> activeRecords,
        string? opinion,
        CancellationToken ct)
    {
        var barcodeIds = new List<long>();
        foreach (var rec in activeRecords)
        {
            var bcId = await ResolveSingleBarcodeIdAsync(rec, ct);
            if (bcId is > 0)
            {
                barcodeIds.Add(bcId.Value);
            }
        }

        if (barcodeIds.Count == 0)
        {
            return;
        }

        var currentBarcodes = (await db.Queryable<BcBarcode>()
                .Where(b => barcodeIds.Contains(b.Id))
                .ToListAsync(ct))
            .ToDictionary(b => b.Id);

        var logs = db.DbMaintenance.IsAnyTable("bc_barcode_log", false)
            ? await db.Queryable<BcBarcodeLog>()
                .Where(l => l.DocPage == def.Code && l.DocId == doc.Id && barcodeIds.Contains(l.BarcodeId))
                .OrderByDescending(l => l.OccurredAt)
                .OrderByDescending(l => l.Id)
                .ToListAsync(ct)
            : [];
        var latestLogByBc = logs.GroupBy(l => l.BarcodeId).ToDictionary(g => g.Key, g => g.First());

        var reverseCmds = new List<BarcodePostingCommand>(activeRecords.Count);
        foreach (var rec in activeRecords)
        {
            var bcId = await ResolveSingleBarcodeIdAsync(rec, ct);
            if (bcId is not > 0 || !currentBarcodes.TryGetValue(bcId.Value, out var currentBc))
            {
                continue;
            }

            latestLogByBc.TryGetValue(bcId.Value, out var lastLog);
            var restoreFlow = InferPreviousFlowStatus(rec.Action, currentBc.FlowStatus);
            var restoreQuality = lastLog?.FromQualityStatus ?? currentBc.QualityStatus;

            reverseCmds.Add(new BarcodePostingCommand(
                bcId.Value,
                BarcodePostingActions.Reverse,
                def.Code,
                doc.Id,
                doc.DocNo,
                rec.Qty > 0m ? rec.Qty : null,
                RestoreFlowStatus: restoreFlow,
                RestoreQualityStatus: restoreQuality,
                RestoreWarehouseId: lastLog?.FromWarehouseId,
                RestoreLocationId: lastLog?.FromLocationId,
                RestoreContainerId: lastLog?.FromContainerId,
                Remark: opinion ?? $"冲销单据 {doc.DocNo}"));
        }

        if (reverseCmds.Count > 0)
        {
            await barcodeApplier.ApplyBatchAsync(reverseCmds, ct);
        }

        foreach (var rec in activeRecords)
        {
            rec.IsReversed = true;
            rec.Action = BarcodePostingActions.Reverse;
            rec.Progress = DocProgresses.NotStarted;
        }
    }

    // ==================== 门禁、扩展点、锁、幂等与日志辅助 ====================

    private async Task EvaluateGatesAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocGateStage stage,
        DocAction? action,
        IParamSnapshot? paramSnapshot,
        long tenantId,
        long userId,
        List<string> warnings,
        ScanResolveResultDto? scanResult = null,
        DocumentLine? targetLine = null,
        IReadOnlyDictionary<string, object?>? payload = null,
        CancellationToken ct = default)
    {
        var bindings = def.Gates.Where(g => g.Stage == stage).ToList();
        foreach (var binding in bindings)
        {
            if (!string.IsNullOrWhiteSpace(binding.ParamKey))
            {
                var enabled = await TryReadBoolParamAsync(binding.ParamKey, doc, paramSnapshot, ct);
                if (!enabled)
                {
                    continue;
                }
            }

            if (!_gatesByCode.TryGetValue(binding.GateCode.Trim(), out var gate))
            {
                throw new InvalidOperationException($"未找到已注册的门禁实现 '{binding.GateCode}'");
            }

            var ctx = new DocumentGateContext
            {
                Definition = def,
                Document = doc,
                Stage = stage,
                Action = action,
                Binding = binding,
                TenantId = tenantId,
                UserId = userId,
                Db = db,
                ParamSnapshot = paramSnapshot,
                ScanResult = scanResult,
                TargetLine = targetLine,
                ActionPayload = payload
            };

            await gate.EvaluateAsync(ctx, ct);
            if (ctx.Warnings.Count > 0)
            {
                warnings.AddRange(ctx.Warnings);
            }
        }
    }

    private async Task RunExtensionsBeforeSaveAsync(DocTypeDefinition def, DocumentExtensionContext ctx, CancellationToken ct)
    {
        foreach (var ext in ResolveExtensions(def))
        {
            await ext.BeforeSaveAsync(ctx, ct);
        }
    }

    private async Task RunExtensionsAfterSaveAsync(DocTypeDefinition def, DocumentExtensionContext ctx, CancellationToken ct)
    {
        foreach (var ext in ResolveExtensions(def))
        {
            await ext.AfterSaveAsync(ctx, ct);
        }
    }

    private async Task RunExtensionsBeforeActionAsync(DocTypeDefinition def, DocumentExtensionContext ctx, CancellationToken ct)
    {
        foreach (var ext in ResolveExtensions(def))
        {
            await ext.BeforeActionAsync(ctx, ct);
        }
    }

    private async Task RunExtensionsAfterActionAsync(DocTypeDefinition def, DocumentExtensionContext ctx, CancellationToken ct)
    {
        foreach (var ext in ResolveExtensions(def))
        {
            await ext.AfterActionAsync(ctx, ct);
        }
    }

    private List<IDocumentExtension> ResolveExtensions(DocTypeDefinition def)
    {
        if (def.Extensions.Count == 0)
        {
            return [];
        }

        var list = new List<IDocumentExtension>(def.Extensions.Count);
        foreach (var code in def.Extensions)
        {
            if (!string.IsNullOrWhiteSpace(code) && _extensionsByCode.TryGetValue(code.Trim(), out var ext))
            {
                list.Add(ext);
            }
        }
        return list;
    }

    private DocumentExtensionContext CreateExtensionContext(
        DocTypeDefinition def,
        DocumentAggregate doc,
        DocAction action,
        long tenantId,
        long orgId,
        long userId,
        IParamSnapshot? paramSnapshot,
        string? opinion = null,
        string? reason = null,
        long? lineId = null,
        IReadOnlyDictionary<string, object?>? payload = null)
        => new()
        {
            Definition = def,
            Document = doc,
            Action = action,
            TenantId = tenantId,
            OrgId = orgId,
            UserId = userId,
            Db = db,
            ParamSnapshot = paramSnapshot,
            Opinion = opinion,
            Reason = reason,
            LineId = lineId,
            Payload = payload
        };

    private void EnsureWarehouseAccess(DocTypeDefinition def, DocumentAggregate doc, DocAction action)
    {
        if (dataScopeContext is not { IsFilterEnabled: true } || dataScopeContext.Current.IsAllWarehouses)
        {
            return;
        }

        var scope = dataScopeContext.Current;
        var hasToWarehouseField = (def.ExtraHeaderFields ?? []).Any(
            f => string.Equals(f.Code, "to_warehouse_id", StringComparison.OrdinalIgnoreCase));

        if (action == DocAction.Execute && hasToWarehouseField && doc.ToWarehouseId is > 0)
        {
            if (!scope.HasWarehouseAccess(doc.ToWarehouseId.Value))
            {
                throw new BizException("当前用户无权操作目标仓库的单据", 403, 403);
            }
            return;
        }

        if (doc.WarehouseId is > 0 && !scope.HasWarehouseAccess(doc.WarehouseId.Value))
        {
            throw new BizException("当前用户无权操作所选仓库的单据", 403, 403);
        }

        foreach (var line in doc.Lines)
        {
            if (line.WarehouseId is > 0 && !scope.HasWarehouseAccess(line.WarehouseId.Value))
            {
                throw new BizException("当前用户无权操作所选仓库的单据", 403, 403);
            }
        }
    }

    private async Task EnsureSelfAuditAllowedAsync(
        DocumentAggregate doc,
        long userId,
        IParamSnapshot? paramSnapshot,
        CancellationToken ct)
    {
        var creatorId = doc.CreatedBy;
        if (creatorId <= 0 || creatorId != userId)
        {
            return;
        }

        if (await TryReadBoolParamAsync(DocumentParamKeys.ForbidSelfAudit, doc, paramSnapshot, ct))
        {
            throw new BizException("已启用禁止自审，制单人不能审核自己创建的单据", 422, 422);
        }
    }

    private async Task<bool> ShouldAutoAuditAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        IParamSnapshot? paramSnapshot,
        CancellationToken ct)
    {
        if (doc.AutoAudit)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(def.AutoAuditParam))
        {
            return false;
        }

        return await TryReadBoolParamAsync(def.AutoAuditParam, doc, paramSnapshot, ct);
    }

    private async Task<bool> TryReadBoolParamAsync(
        string paramKey,
        DocumentAggregate doc,
        IParamSnapshot? paramSnapshot,
        CancellationToken ct)
    {
        var key = paramKey.Trim();
        var resolveCtx = new ParamResolveContext(
            MaterialId: doc.Lines.Count == 1 ? doc.Lines[0].MaterialId : null,
            PartnerId: doc.PartnerId,
            WarehouseId: doc.WarehouseId);

        try
        {
            var raw = paramSnapshot is not null
                ? paramSnapshot.GetRaw(key, resolveCtx)
                : await paramResolver.GetRawAsync(key, resolveCtx, ct);

            var normalized = raw.Trim();
            return string.Equals(normalized, "1", StringComparison.Ordinal)
                   || string.Equals(normalized, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return false;
        }
    }

    private async Task<IParamSnapshot?> TryCreateParamSnapshotAsync(CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("sys_param_def", false))
        {
            return null;
        }

        return await paramResolver.CreateSnapshotAsync(ct);
    }

    private async Task EnsureNotHeldAsync(string docType, long recordId, long tenantId, CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            return;
        }

        var hold = await db.Queryable<LcHold>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.PageCode == docType && h.RecordId == recordId && h.IsActive)
            .FirstAsync(ct);

        if (hold is not null)
        {
            throw new BizException($"单据已挂起，不允许执行当前操作（原因：{hold.Reason}）", 422, 422);
        }
    }

    private async Task InsertOpinionAsync(
        long tenantId,
        string pageCode,
        long recordId,
        string action,
        string opinion,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_opinion", false))
        {
            return;
        }

        await db.Insertable(new LcOpinion
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            PageCode = pageCode,
            RecordId = recordId,
            Action = action,
            Opinion = opinion,
            OperatorId = userId,
            At = now
        }).ExecuteCommandAsync(ct);
    }

    private async Task<T?> TryReplayIdempotentAsync<T>(
        long tenantId,
        long userId,
        string pageCode,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        CancellationToken ct)
        where T : class
    {
        var key = idempotencyKey?.Trim();
        var dedup = bizDedupKey?.Trim();
        if ((string.IsNullOrEmpty(key) && string.IsNullOrEmpty(dedup))
            || !db.DbMaintenance.IsAnyTable("lc_command_request", false))
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        LcCommandRequest? existing = null;

        if (!string.IsNullOrEmpty(key))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.UserId == userId
                         && r.IdempotencyKey == key && r.ExpireAt > now)
                .FirstAsync(ct);
        }

        if (existing is null && !string.IsNullOrEmpty(dedup))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.PageCode == pageCode
                         && r.CommandType == commandType && r.BizDedupKey == dedup && r.ExpireAt > now)
                .FirstAsync(ct);
        }

        if (existing is null || string.IsNullOrWhiteSpace(existing.ResultJson))
        {
            return null;
        }

        return JsonSerializer.Deserialize<T>(existing.ResultJson, AdminJsonOptions.Default);
    }

    private async Task SaveIdempotentSnapshotAsync(
        long tenantId,
        long userId,
        string pageCode,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        object? resultObj,
        DateTime now,
        CancellationToken ct)
    {
        var key = idempotencyKey?.Trim();
        var dedup = bizDedupKey?.Trim();
        if ((string.IsNullOrEmpty(key) && string.IsNullOrEmpty(dedup))
            || !db.DbMaintenance.IsAnyTable("lc_command_request", false))
        {
            return;
        }

        var effectiveKey = string.IsNullOrEmpty(key) ? $"biz:{pageCode}:{commandType}:{dedup}" : key;

        await db.Deleteable<LcCommandRequest>()
            .Where(r => r.TenantId == tenantId && r.UserId == userId && r.IdempotencyKey == effectiveKey && r.ExpireAt <= now)
            .ExecuteCommandAsync(ct);

        await db.Insertable(new LcCommandRequest
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            UserId = userId,
            IdempotencyKey = effectiveKey,
            PageCode = pageCode,
            CommandType = commandType,
            BizDedupKey = dedup,
            ResultJson = JsonSerializer.Serialize(resultObj ?? new { ok = true }, AdminJsonOptions.Default),
            HttpStatusCode = 200,
            ExpireAt = now.AddHours(24)
        }).ExecuteCommandAsync(ct);
    }

    private static List<(DocumentLine Line, decimal Qty)> SelectExecutableLines(
        DocumentAggregate doc,
        DocumentActionRequest request)
    {
        var result = new List<(DocumentLine, decimal)>();
        if (request.LineId is > 0)
        {
            var line = doc.Lines.FirstOrDefault(l => l.Id == request.LineId.Value)
                ?? throw new BizException($"目标明细行 {request.LineId.Value} 不存在", 404, 404);

            var remaining = line.Qty - line.ExecutedQty;
            var execQty = request.Qty ?? remaining;
            if (execQty <= 0m)
            {
                throw new BizException("目标明细行已全部执行，剩余可执行数量为 0", 422, 422);
            }
            if (execQty > remaining)
            {
                throw new BizException($"执行数量 {execQty:0.######} 超出明细行剩余数量 {remaining:0.######}", 422, 422);
            }

            result.Add((line, execQty));
            return result;
        }

        foreach (var line in doc.Lines)
        {
            var remaining = line.Qty - line.ExecutedQty;
            if (remaining > 0m)
            {
                result.Add((line, remaining));
            }
        }

        if (result.Count == 0)
        {
            throw new BizException($"单据「{doc.DocNo}」没有可执行的明细行", 422, 422);
        }

        return result;
    }

    private static void ApplyStockResultToDocument(
        DocumentAggregate doc,
        IReadOnlyList<(DocumentLine Line, decimal Qty)> targets,
        StockExecutionResult res,
        string barcodeAction)
    {
        doc.PostingId = res.PostingId;
        doc.ReversedPostingId = null;

        var executedByLine = new Dictionary<long, decimal>();
        foreach (var resLine in res.Lines)
        {
            if (resLine.SourceLineId is > 0)
            {
                executedByLine[resLine.SourceLineId.Value] =
                    executedByLine.GetValueOrDefault(resLine.SourceLineId.Value) + resLine.Qty;
            }
        }

        for (var i = 0; i < targets.Count; i++)
        {
            var (line, plannedQty) = targets[i];
            var actualExecuted = executedByLine.TryGetValue(line.Id, out var summed) ? summed : plannedQty;
            line.ExecutedQty += actualExecuted;
            line.PostingId = res.PostingId;

            var matchedResLines = res.Lines.Where(l => l.SourceLineId == line.Id).ToList();
            if (matchedResLines.Count == 0 && i < res.Lines.Count)
            {
                matchedResLines.Add(res.Lines[i]);
            }

            foreach (var rl in matchedResLines)
            {
                if (rl.InTransitId.HasValue)
                {
                    line.InTransitId = rl.InTransitId.Value;
                }
                SyncBarcodeResults(doc, line.Id, rl.Barcodes, barcodeAction);
            }
        }
    }

    private static void SyncBarcodeResults(
        DocumentAggregate doc,
        long lineId,
        IReadOnlyList<BarcodePostingResult> results,
        string? barcodeAction)
    {
        if (results.Count == 0)
        {
            return;
        }

        var lineRecords = doc.GetBarcodesForLine(lineId);
        foreach (var br in results)
        {
            var rec = lineRecords.FirstOrDefault(r => r.BarcodeId == br.BarcodeId || string.Equals(r.BarcodeCode, br.Code, StringComparison.Ordinal));
            if (rec is null)
            {
                continue;
            }

            rec.BarcodeId ??= br.BarcodeId;
            if (string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                rec.BarcodeCode = br.Code;
            }
            if (br.SplitChildBarcodeId.HasValue)
            {
                rec.ResultBarcodeId = br.SplitChildBarcodeId.Value;
                rec.ResultBarcodeCode = br.SplitChildCode;
            }
            rec.Action = barcodeAction ?? rec.Action;
            rec.IsReversed = false;
            rec.Progress = DocProgresses.Completed;
        }
    }

    private async Task<List<BarcodePostingSpec>> ResolveBarcodeSpecsAsync(
        long tenantId,
        IReadOnlyList<DocumentBarcodeRecord> records,
        CancellationToken ct)
    {
        var specs = new List<BarcodePostingSpec>();
        foreach (var rec in records)
        {
            if (rec.BarcodeId is > 0)
            {
                specs.Add(new BarcodePostingSpec(rec.BarcodeId.Value, rec.Qty > 0m ? rec.Qty : null));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                var bc = await db.Queryable<BcBarcode>().Where(b => b.Code == rec.BarcodeCode.Trim()).FirstAsync(ct);
                if (bc is not null)
                {
                    if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase) && containerService is not null)
                    {
                        var container = await db.Queryable<BcContainer>().Where(c => c.Code == bc.Code).FirstAsync(ct);
                        if (container is not null)
                        {
                            var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, container.Id, ct);
                            specs.AddRange(expanded.Select(x => new BarcodePostingSpec(x.Id, x.Qty)));
                            continue;
                        }
                    }

                    specs.Add(new BarcodePostingSpec(bc.Id, rec.Qty > 0m ? rec.Qty : bc.Qty));
                    continue;
                }
            }

            if (rec.ContainerId is > 0 && containerService is not null)
            {
                var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, rec.ContainerId.Value, ct);
                specs.AddRange(expanded.Select(x => new BarcodePostingSpec(x.Id, x.Qty)));
            }
        }

        return specs;
    }

    private async Task<long?> ResolveSingleBarcodeIdAsync(DocumentBarcodeRecord rec, CancellationToken ct)
    {
        if (rec.BarcodeId is > 0)
        {
            return rec.BarcodeId.Value;
        }

        if (!string.IsNullOrWhiteSpace(rec.BarcodeCode))
        {
            var bc = await db.Queryable<BcBarcode>()
                .Where(b => b.Code == rec.BarcodeCode.Trim())
                .Select(b => new { b.Id })
                .FirstAsync(ct);
            return bc?.Id;
        }

        return null;
    }

    private static List<BarcodePostingSpec>? BuildSpecsFromDocBarcodes(IReadOnlyList<DocumentBarcodeRecord> records)
    {
        var list = records
            .Where(r => r.BarcodeId is > 0)
            .Select(r => new BarcodePostingSpec(r.BarcodeId!.Value, r.Qty > 0m ? r.Qty : null))
            .ToList();
        return list.Count > 0 ? list : null;
    }

    private static List<string>? BuildCodesFromDocBarcodes(IReadOnlyList<DocumentBarcodeRecord> records)
    {
        var list = records
            .Where(r => r.BarcodeId is not > 0 && !string.IsNullOrWhiteSpace(r.BarcodeCode))
            .Select(r => r.BarcodeCode.Trim())
            .ToList();
        return list.Count > 0 ? list : null;
    }

    private static List<string>? BuildContainersFromDocBarcodes(IReadOnlyList<DocumentBarcodeRecord> records)
    {
        var list = records
            .Where(r => r.BarcodeId is not > 0 && string.IsNullOrWhiteSpace(r.BarcodeCode) && !string.IsNullOrWhiteSpace(r.ContainerCode))
            .Select(r => r.ContainerCode!.Trim())
            .ToList();
        return list.Count > 0 ? list : null;
    }

    private async Task<List<long>> CollectActivePostingIdsAsync(
        string docType,
        DocumentAggregate doc,
        CancellationToken ct)
    {
        var ids = new HashSet<long>();
        if (doc.PostingId is > 0)
        {
            ids.Add(doc.PostingId.Value);
        }
        foreach (var line in doc.Lines)
        {
            if (line.PostingId is > 0)
            {
                ids.Add(line.PostingId.Value);
            }
        }

        if (db.DbMaintenance.IsAnyTable("inv_posting", false))
        {
            var dbPostings = await db.Queryable<InvPosting>()
                .Where(p => p.SourcePage == docType && p.SourceId == doc.Id && !p.IsReversed && p.Action != "reverse")
                .OrderByDescending(p => p.PostedAt)
                .OrderByDescending(p => p.Id)
                .Select(p => p.Id)
                .ToListAsync(ct);

            foreach (var pid in dbPostings)
            {
                ids.Add(pid);
            }
        }

        return ids.OrderByDescending(x => x).ToList();
    }

    private async Task<List<long>> FilterUnreversedPostingsAsync(List<long> postingIds, CancellationToken ct)
    {
        if (postingIds.Count == 0 || !db.DbMaintenance.IsAnyTable("inv_posting", false))
        {
            return postingIds;
        }

        var postings = await db.Queryable<InvPosting>()
            .Where(p => postingIds.Contains(p.Id))
            .ToListAsync(ct);

        return postings
            .Where(p => !p.IsReversed)
            .OrderByDescending(p => p.PostedAt)
            .ThenByDescending(p => p.Id)
            .Select(p => p.Id)
            .ToList();
    }

    private static string InferPreviousFlowStatus(string? action, string currentFlowStatus)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            return BarcodeFlowStatuses.Created;
        }

        return action.Trim().ToLowerInvariant() switch
        {
            BarcodePostingActions.Receive => BarcodeFlowStatuses.Created,
            BarcodePostingActions.Inspect => currentFlowStatus,
            BarcodePostingActions.Putaway => BarcodeFlowStatuses.Created,
            BarcodePostingActions.Return => BarcodeFlowStatuses.Issued,
            BarcodePostingActions.Move => BarcodeFlowStatuses.InStock,
            BarcodePostingActions.TransferOut => BarcodeFlowStatuses.InStock,
            BarcodePostingActions.TransferIn => BarcodeFlowStatuses.InTransit,
            BarcodePostingActions.Issue or BarcodePostingActions.ScrapIssue => BarcodeFlowStatuses.InStock,
            _ => BarcodeFlowStatuses.Created
        };
    }

    private static void NormalizeAggregateChildren(DocumentAggregate doc)
    {
        var lineIndex = 1;
        foreach (var line in doc.Lines)
        {
            if (line.Id <= 0)
            {
                line.Id = SnowFlakeSingle.Instance.NextId();
            }
            line.HeaderId = doc.Id;
            if (line.Sort <= 0)
            {
                line.Sort = lineIndex;
            }
            if (line.Version <= 0)
            {
                line.Version = 1;
            }
            lineIndex++;
        }

        var bcIndex = 1;
        foreach (var bc in doc.Barcodes)
        {
            if (bc.Id <= 0)
            {
                bc.Id = SnowFlakeSingle.Instance.NextId();
            }
            bc.HeaderId = doc.Id;
            if (bc.Sort <= 0)
            {
                bc.Sort = bcIndex;
            }
            if (bc.Version <= 0)
            {
                bc.Version = 1;
            }
            bcIndex++;
        }
    }

    private static IReadOnlyDictionary<string, object?>? BuildGateActionPayload(DocumentActionRequest request)
    {
        if (request.LineId is not > 0 && !request.Qty.HasValue && request.Payload is null)
        {
            return null;
        }

        var dict = request.Payload is not null
            ? new Dictionary<string, object?>(request.Payload, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        if (request.LineId is > 0)
        {
            dict["lineId"] = request.LineId.Value;
        }
        if (request.Qty.HasValue)
        {
            dict["qty"] = request.Qty.Value;
        }
        return dict;
    }

    private static DocGateStage MapActionToGateStage(DocAction action)
        => action switch
        {
            DocAction.Save => DocGateStage.Save,
            DocAction.Confirm => DocGateStage.Confirm,
            DocAction.Unconfirm => DocGateStage.Unconfirm,
            DocAction.Audit => DocGateStage.Audit,
            DocAction.Unaudit => DocGateStage.Unaudit,
            DocAction.Reject => DocGateStage.Reject,
            DocAction.Execute => DocGateStage.Execute,
            DocAction.Unexecute => DocGateStage.Unexecute,
            DocAction.RevokeLine => DocGateStage.RevokeLine,
            DocAction.Close => DocGateStage.Close,
            DocAction.Reopen => DocGateStage.Reopen,
            DocAction.Delete => DocGateStage.Delete,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

    private static string BuildExecutionIdempotencyKey(string docType, long docId, DocumentActionRequest request)
    {
        var suffix = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : request.IdempotencyKey.Trim();
        return $"doc:{docType}:{docId}:{request.Action.ToString().ToLowerInvariant()}:{suffix}";
    }

    private static DocumentCommandResult AsDuplicatedResult(DocumentCommandResult source)
        => new()
        {
            Document = source.Document,
            Duplicated = true,
            AutoAudited = source.AutoAudited,
            PostingId = source.PostingId,
            ReversedPostingId = source.ReversedPostingId,
            Warnings = source.Warnings,
            Data = source.Data
        };

    private (long TenantId, long OrgId, long UserId) ResolveActor()
        => (
            currentTenant.TenantId ?? currentUser.TenantId ?? 0,
            currentUser.OrgId ?? 0,
            currentUser.UserId ?? 0
        );

    private static void RecalculateDerivedAmounts(DocTypeDefinition def, DocumentAggregate doc)
    {
        var unitPriceSpec = def.ExtraLineFields?.FirstOrDefault(f =>
            string.Equals(f.Code, "unit_price", StringComparison.OrdinalIgnoreCase));
        var lineAmountSpec = def.ExtraLineFields?.FirstOrDefault(f =>
            string.Equals(f.Code, "amount", StringComparison.OrdinalIgnoreCase));

        if (unitPriceSpec is not null && lineAmountSpec is not null)
        {
            var amountScale = Math.Clamp(lineAmountSpec.Scale ?? 4, 0, 8);
            foreach (var line in doc.Lines)
            {
                var unitPrice = ReadExtraDecimal(line.ExtraFields, "unit_price") ?? 0m;
                var amount = Math.Round(line.Qty * unitPrice, amountScale, MidpointRounding.AwayFromZero);
                line.ExtraFields["amount"] = amount;
            }
        }

        var headerTotalSpec = def.ExtraHeaderFields?.FirstOrDefault(f =>
            string.Equals(f.Code, "total_amount", StringComparison.OrdinalIgnoreCase));
        if (headerTotalSpec is not null && lineAmountSpec is not null)
        {
            var totalScale = Math.Clamp(headerTotalSpec.Scale ?? 4, 0, 8);
            decimal total = 0m;
            foreach (var line in doc.Lines)
            {
                total += ReadExtraDecimal(line.ExtraFields, "amount") ?? 0m;
            }
            doc.ExtraFields["total_amount"] = Math.Round(total, totalScale, MidpointRounding.AwayFromZero);
        }
    }

    private static decimal? ReadExtraDecimal(IReadOnlyDictionary<string, object?> extraFields, string key)
    {
        foreach (var (k, raw) in extraFields)
        {
            if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return raw switch
            {
                null => null,
                decimal d => d,
                int i => i,
                long l => l,
                double db => (decimal)db,
                float f => (decimal)f,
                JsonElement { ValueKind: JsonValueKind.Number } el when el.TryGetDecimal(out var dec) => dec,
                JsonElement { ValueKind: JsonValueKind.String } el when decimal.TryParse(
                    el.GetString(),
                    NumberStyles.Any,
                    CultureInfo.InvariantCulture,
                    out var dec) => dec,
                string s when decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec) => dec,
                _ => null
            };
        }

        return null;
    }

    private static DateTime? ReadExtraDateTime(IReadOnlyDictionary<string, object?> extraFields, params string[] keys)
    {
        foreach (var targetKey in keys)
        {
            foreach (var (k, raw) in extraFields)
            {
                if (!string.Equals(k, targetKey, StringComparison.OrdinalIgnoreCase) || raw is null)
                {
                    continue;
                }

                switch (raw)
                {
                    case DateTime dt:
                        return dt;
                    case DateTimeOffset dto:
                        return dto.DateTime;
                    case DateOnly d:
                        return d.ToDateTime(TimeOnly.MinValue);
                    case JsonElement { ValueKind: JsonValueKind.String } el:
                        var s = el.GetString();
                        if (!string.IsNullOrWhiteSpace(s) && DateTime.TryParse(
                                s,
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind,
                                out var parsedEl))
                        {
                            return parsedEl;
                        }
                        break;
                    case string str when !string.IsNullOrWhiteSpace(str):
                        if (DateTime.TryParse(
                                str,
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind,
                                out var parsedStr))
                        {
                            return parsedStr;
                        }
                        break;
                }
            }
        }

        return null;
    }

    private void FlushLogs(List<LogEntryBase> logs)
    {
        if (logQueue is null || logs.Count == 0)
        {
            return;
        }

        foreach (var entry in logs)
        {
            logQueue.Enqueue(entry);
        }
    }
}
