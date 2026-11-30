using System.Globalization;
using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.System.Params;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Documents.SystemBinding;

/// <summary>
/// 低代码系统表动作调用通用单据内核后的返回载荷（透传状态、进度、版本、过账 ID 与警告提示）。
/// </summary>
public sealed record DocumentSystemActionResult(
    string DocumentId,
    string DocNo,
    int DocStatus,
    int Progress,
    int Version,
    long? PostingId,
    long? ReversedPostingId,
    bool AutoAudited,
    IReadOnlyList<string> Warnings,
    object? Data);

/// <summary>
/// 将低代码 <see cref="ISystemPageWriter"/> 委托给通用单据内核 <see cref="IDocumentCommands"/> 的统一适配器：
/// 复用 <see cref="LowCode.Runtime.LowCodeCommandPipeline"/> 外层事务与行锁，避免双重自增 <c>Version</c> 或嵌套事务，
/// 并在状态变更或动作执行后透传内核产生的 <c>Warnings</c>。
/// </summary>
public sealed class DocumentSystemPageWriter(
    DocTypeDefinition definition,
    IDocumentCommands documentCommands,
    IEnumerable<IDocumentGate> gates,
    IParamResolver paramResolver,
    IHttpContextAccessor? httpContextAccessor = null) : ISystemPageWriter
{
    public const string WarningsHeaderName = "X-Document-Warnings";

    private static readonly HashSet<string> StandardHeaderFieldKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
        "doc_no", "doc_type", "doc_status", "progress", "no_source", "version", "row_version",
        "partner_id", "warehouse_id", "to_warehouse_id", "confirmed_by", "confirmed_at",
        "audited_by", "audited_at", "closed_by", "closed_at", "posting_id", "reversed_posting_id",
        "auto_audit", "source_doc_no", "remark"
    };

    private static readonly HashSet<string> StandardLineFieldKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
        "header_id", "sort", "version", "progress", "material_id", "uom_id", "qty", "executed_qty",
        "received_qty", "qualified_qty", "unqualified_qty", "returned_qty", "warehouse_id", "location_id",
        "to_warehouse_id", "to_location_id", "lot_no", "source_page", "source_id", "source_line_id",
        "in_transit_id", "posting_id", "remark"
    };

    private static readonly HashSet<string> StandardBarcodeFieldKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
        "header_id", "line_id", "sort", "version", "progress", "barcode_id", "barcode_code",
        "container_id", "container_code", "material_id", "lot_no", "qty", "warehouse_id", "location_id",
        "result_barcode_id", "result_barcode_code", "action", "is_reversed", "remark"
    };

    private readonly Dictionary<string, IDocumentGate> _gatesByCode = gates
        .Where(g => !string.IsNullOrWhiteSpace(g.Code))
        .GroupBy(g => g.Code.Trim(), StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

    /// <summary>记录刚在 SaveAsync 中由内核自动完成审核的单据及其警告，避免 LowCodeCommandPipeline 紧随其后的 autoAudit 二次重复审核。</summary>
    private readonly Dictionary<long, IReadOnlyList<string>> _autoAuditedDuringSave = [];

    public string SourceCode => definition.Code;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        DocumentAggregate? existing = null;
        if (context.IsUpdate && context.RecordId > 0)
        {
            existing = await documentCommands.GetByIdAsync(definition.Code, context.RecordId, ct);
        }

        var aggregate = BuildAggregateFromContext(context, existing);
        var saveBindings = definition.Gates.Where(g => g.Stage == DocGateStage.Save).ToList();
        if (saveBindings.Count == 0)
        {
            return;
        }

        var paramSnapshot = await TryCreateParamSnapshotAsync(context.Db, ct);
        foreach (var binding in saveBindings)
        {
            if (!string.IsNullOrWhiteSpace(binding.ParamKey))
            {
                var enabled = await TryReadBoolParamAsync(binding.ParamKey, aggregate, paramSnapshot, ct);
                if (!enabled)
                {
                    continue;
                }
            }

            if (!_gatesByCode.TryGetValue(binding.GateCode.Trim(), out var gate))
            {
                throw new InvalidOperationException($"未找到已注册的门禁实现 '{binding.GateCode}'");
            }

            await gate.EvaluateAsync(new DocumentGateContext
            {
                Definition = definition,
                Document = aggregate,
                Stage = DocGateStage.Save,
                Action = DocAction.Save,
                Binding = binding,
                TenantId = context.TenantId,
                UserId = context.UserId,
                Db = context.Db,
                ParamSnapshot = paramSnapshot
            }, ct);
        }
    }

    public async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        DocumentAggregate? existing = null;
        if (context.IsUpdate && context.RecordId > 0)
        {
            existing = await documentCommands.GetByIdAsync(definition.Code, context.RecordId, ct)
                ?? throw new BizException("单据不存在", 404, 404);
        }

        var aggregate = BuildAggregateFromContext(context, existing);

        // LowCodeCommandPipeline 已通过外层 Idempotency-Key 控制幂等，此处不重复写 lc_command_request
        var result = await documentCommands.SaveAsync(new DocumentSaveRequest
        {
            DocType = definition.Code,
            Document = aggregate,
            ExpectedVersion = context.IsUpdate ? (context.ExpectedVersion ?? existing?.Version) : null,
            IdempotencyKey = null,
            BizDedupKey = null
        }, ct);

        if (!context.IsUpdate && result.AutoAudited)
        {
            _autoAuditedDuringSave[result.Document.Id] = result.Warnings;
        }

        EmitWarningsHeader(result.Warnings);
        return result.Document.Id;
    }

    public async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var id in context.Ids)
        {
            await documentCommands.DeleteAsync(definition.Code, id, idempotencyKey: null, ct);
        }
    }

    public async Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var docAction = ResolveStatusDocAction(context.Action);
        var warnings = new List<string>();

        foreach (var id in context.Ids)
        {
            // 若本次 Create 刚由内核 AutoAudit 自动完成确认+审核，跳过管线补发的 confirm/audit 防止状态重复迁移报错
            if (docAction == DocAction.Confirm && _autoAuditedDuringSave.ContainsKey(id))
            {
                continue;
            }

            if (docAction == DocAction.Audit && _autoAuditedDuringSave.Remove(id, out var autoWarnings))
            {
                warnings.AddRange(autoWarnings);
                continue;
            }

            var res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
            {
                DocType = definition.Code,
                DocumentId = id,
                Action = docAction,
                Opinion = context.Opinion,
                Reason = context.Opinion,
                OverrideReason = TransitionRuntimeExecutionScope.Current?.OverrideReason,
                IdempotencyKey = null,
                BizDedupKey = null
            }, ct);

            if (res.Warnings.Count > 0)
            {
                warnings.AddRange(res.Warnings);
            }
        }

        EmitWarningsHeader(warnings);
    }

    public async Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            throw new BizException($"操作 '{context.ActionCode}' 必须指定目标单据", 400, 400);
        }

        var docAction = ResolveCustomDocAction(context.Handler, context.ActionCode);
        var payloadObjMap = ConvertPayloadMap(context.Payload);
        var opinion = ReadPayloadString(context.Payload, "opinion");
        var reason = ReadPayloadString(context.Payload, "reason");
        var lineId = ReadPayloadLong(context.Payload, "lineId");
        var qty = ReadPayloadDecimal(context.Payload, "qty");
        var expectedVersion = ReadPayloadInt(context.Payload, "expectedVersion")
            ?? ReadPayloadInt(context.Payload, "version");
        var allowedStocktakeId = ReadPayloadLong(context.Payload, "allowedStocktakeId");
        var allowFifoOverride = ReadPayloadBool(context.Payload, "allowFifoOverride");
        var overrideReason = ReadPayloadString(context.Payload, "overrideReason")
            ?? TransitionRuntimeExecutionScope.Current?.OverrideReason;
        var authorizedByUserId = ReadPayloadLong(context.Payload, "authorizedByUserId");

        var results = new List<DocumentSystemActionResult>(context.Ids.Count);
        var allWarnings = new List<string>();

        foreach (var id in context.Ids)
        {
            var res = await documentCommands.ExecuteActionAsync(new DocumentActionRequest
            {
                DocType = definition.Code,
                DocumentId = id,
                Action = docAction,
                ExpectedVersion = expectedVersion,
                Opinion = opinion,
                Reason = reason,
                LineId = lineId,
                Qty = qty,
                AllowedStocktakeId = allowedStocktakeId,
                AllowFifoOverride = allowFifoOverride,
                OverrideReason = overrideReason,
                AuthorizedByUserId = authorizedByUserId,
                Payload = payloadObjMap,
                IdempotencyKey = null,
                BizDedupKey = null
            }, ct);

            if (res.Warnings.Count > 0)
            {
                allWarnings.AddRange(res.Warnings);
            }

            results.Add(new DocumentSystemActionResult(
                DocumentId: res.Document.Id.ToString(CultureInfo.InvariantCulture),
                DocNo: res.Document.DocNo,
                DocStatus: res.Document.DocStatus,
                Progress: res.Document.Progress,
                Version: res.Document.Version,
                PostingId: res.PostingId,
                ReversedPostingId: res.ReversedPostingId,
                AutoAudited: res.AutoAudited,
                Warnings: res.Warnings,
                Data: res.Data));
        }

        EmitWarningsHeader(allWarnings);
        return results.Count == 1 ? results[0] : results;
    }

    private DocumentAggregate BuildAggregateFromContext(
        SystemWriteContext context,
        DocumentAggregate? existing)
    {
        var header = context.HeaderValues;
        var doc = new DocumentAggregate
        {
            Id = context.IsUpdate ? context.RecordId : 0,
            TenantId = context.TenantId,
            OrgId = existing?.OrgId ?? context.OrgId,
            DocType = definition.Code,
            DocNo = ReadString(header, "doc_no") ?? existing?.DocNo ?? string.Empty,
            DocStatus = existing?.DocStatus ?? DocStatuses.Draft,
            Progress = existing?.Progress ?? DocProgresses.NotStarted,
            NoSource = header.ContainsKey("no_source") ? ReadBool(header, "no_source") : (existing?.NoSource ?? false),
            Version = context.ExpectedVersion ?? existing?.Version ?? 1,
            PartnerId = header.ContainsKey("partner_id") ? ReadNullableLong(header, "partner_id") : existing?.PartnerId,
            WarehouseId = header.ContainsKey("warehouse_id") ? ReadNullableLong(header, "warehouse_id") : existing?.WarehouseId,
            ToWarehouseId = header.ContainsKey("to_warehouse_id") ? ReadNullableLong(header, "to_warehouse_id") : existing?.ToWarehouseId,
            AutoAudit = header.ContainsKey("auto_audit") ? ReadBool(header, "auto_audit") : (existing?.AutoAudit ?? false),
            SourceDocNo = header.ContainsKey("source_doc_no") ? ReadString(header, "source_doc_no") : existing?.SourceDocNo,
            Remark = header.ContainsKey("remark") ? ReadString(header, "remark") : existing?.Remark
        };

        if (existing is not null)
        {
            foreach (var (k, v) in existing.ExtraFields)
            {
                doc.ExtraFields[k] = v;
            }
        }

        foreach (var (key, val) in header)
        {
            if (!string.IsNullOrWhiteSpace(key) && !StandardHeaderFieldKeys.Contains(key))
            {
                doc.ExtraFields[key.Trim()] = NormalizeValue(val);
            }
        }

        if (context.DetailRows.TryGetValue("lines", out var lineRows))
        {
            var existingLinesById = existing?.Lines.ToDictionary(l => l.Id) ?? new Dictionary<long, DocumentLine>();
            var lineLinks = context.SourceLink?.LineLinks;
            for (var i = 0; i < lineRows.Count; i++)
            {
                var row = lineRows[i];
                var lineId = ReadNullableLong(row, "id") ?? 0;
                existingLinesById.TryGetValue(lineId, out var existingLine);

                var matchedLineLink = lineLinks?
                    .FirstOrDefault(ll => ll.TargetRowIndex == i)
                    ?? (lineLinks is { Count: > 0 } && lineLinks.Count == lineRows.Count && lineLinks[i].TargetRowIndex is null
                        ? lineLinks[i]
                        : null);

                var explicitSourcePage = row.ContainsKey("source_page") ? ReadString(row, "source_page") : null;
                var explicitSourceId = row.ContainsKey("source_id") ? ReadNullableLong(row, "source_id") : null;
                var explicitSourceLineId = row.ContainsKey("source_line_id") ? ReadNullableLong(row, "source_line_id") : null;

                var line = new DocumentLine
                {
                    Id = lineId,
                    HeaderId = doc.Id,
                    Sort = ReadNullableInt(row, "sort") ?? (i + 1),
                    Version = existingLine?.Version ?? 1,
                    Progress = existingLine?.Progress ?? DocProgresses.NotStarted,
                    MaterialId = ReadNullableLong(row, "material_id") ?? existingLine?.MaterialId ?? 0,
                    UomId = row.ContainsKey("uom_id") ? ReadNullableLong(row, "uom_id") : existingLine?.UomId,
                    Qty = ReadNullableDecimal(row, "qty") ?? existingLine?.Qty ?? 0m,
                    ExecutedQty = row.ContainsKey("executed_qty") ? (ReadNullableDecimal(row, "executed_qty") ?? 0m) : (existingLine?.ExecutedQty ?? 0m),
                    ReceivedQty = row.ContainsKey("received_qty") ? (ReadNullableDecimal(row, "received_qty") ?? 0m) : (existingLine?.ReceivedQty ?? 0m),
                    QualifiedQty = row.ContainsKey("qualified_qty") ? (ReadNullableDecimal(row, "qualified_qty") ?? 0m) : (existingLine?.QualifiedQty ?? 0m),
                    UnqualifiedQty = row.ContainsKey("unqualified_qty") ? (ReadNullableDecimal(row, "unqualified_qty") ?? 0m) : (existingLine?.UnqualifiedQty ?? 0m),
                    ReturnedQty = row.ContainsKey("returned_qty") ? (ReadNullableDecimal(row, "returned_qty") ?? 0m) : (existingLine?.ReturnedQty ?? 0m),
                    WarehouseId = row.ContainsKey("warehouse_id") ? ReadNullableLong(row, "warehouse_id") : existingLine?.WarehouseId,
                    LocationId = row.ContainsKey("location_id") ? ReadNullableLong(row, "location_id") : existingLine?.LocationId,
                    ToWarehouseId = row.ContainsKey("to_warehouse_id") ? ReadNullableLong(row, "to_warehouse_id") : existingLine?.ToWarehouseId,
                    ToLocationId = row.ContainsKey("to_location_id") ? ReadNullableLong(row, "to_location_id") : existingLine?.ToLocationId,
                    LotNo = row.ContainsKey("lot_no") ? ReadString(row, "lot_no") : existingLine?.LotNo,
                    SourcePage = !string.IsNullOrWhiteSpace(explicitSourcePage)
                        ? explicitSourcePage
                        : (existingLine?.SourcePage ?? (string.IsNullOrWhiteSpace(context.SourceLink?.FromPage) ? null : context.SourceLink!.FromPage.Trim())),
                    SourceId = explicitSourceId is > 0
                        ? explicitSourceId
                        : (existingLine?.SourceId ?? (matchedLineLink?.FromId > 0 ? matchedLineLink.FromId : (context.SourceLink?.FromId > 0 ? context.SourceLink.FromId : null))),
                    SourceLineId = explicitSourceLineId is > 0
                        ? explicitSourceLineId
                        : (existingLine?.SourceLineId ?? (matchedLineLink?.FromLineId is > 0 ? matchedLineLink.FromLineId : context.SourceLink?.FromLineId)),
                    InTransitId = row.ContainsKey("in_transit_id") ? ReadNullableLong(row, "in_transit_id") : existingLine?.InTransitId,
                    PostingId = existingLine?.PostingId,
                    Remark = row.ContainsKey("remark") ? ReadString(row, "remark") : existingLine?.Remark
                };

                if (existingLine is not null)
                {
                    foreach (var (k, v) in existingLine.ExtraFields)
                    {
                        line.ExtraFields[k] = v;
                    }
                }

                foreach (var (key, val) in row)
                {
                    if (!string.IsNullOrWhiteSpace(key) && !StandardLineFieldKeys.Contains(key))
                    {
                        line.ExtraFields[key.Trim()] = NormalizeValue(val);
                    }
                }

                doc.Lines.Add(line);
            }
        }
        else if (existing is not null)
        {
            doc.Lines.AddRange(existing.Lines);
        }

        if (context.DetailRows.TryGetValue("barcodes", out var barcodeRows) && barcodeRows.Count > 0)
        {
            for (var i = 0; i < barcodeRows.Count; i++)
            {
                var row = barcodeRows[i];
                var bc = new DocumentBarcodeRecord
                {
                    Id = ReadNullableLong(row, "id") ?? 0,
                    HeaderId = doc.Id,
                    LineId = ReadNullableLong(row, "line_id"),
                    Sort = ReadNullableInt(row, "sort") ?? (i + 1),
                    BarcodeId = ReadNullableLong(row, "barcode_id"),
                    BarcodeCode = ReadString(row, "barcode_code") ?? string.Empty,
                    ContainerId = ReadNullableLong(row, "container_id"),
                    ContainerCode = ReadString(row, "container_code"),
                    MaterialId = ReadNullableLong(row, "material_id"),
                    LotNo = ReadString(row, "lot_no"),
                    Qty = ReadNullableDecimal(row, "qty") ?? 0m,
                    WarehouseId = ReadNullableLong(row, "warehouse_id"),
                    LocationId = ReadNullableLong(row, "location_id"),
                    ResultBarcodeId = ReadNullableLong(row, "result_barcode_id"),
                    ResultBarcodeCode = ReadString(row, "result_barcode_code"),
                    Action = ReadString(row, "action"),
                    IsReversed = ReadBool(row, "is_reversed"),
                    Remark = ReadString(row, "remark")
                };

                foreach (var (key, val) in row)
                {
                    if (!string.IsNullOrWhiteSpace(key) && !StandardBarcodeFieldKeys.Contains(key))
                    {
                        bc.ExtraFields[key.Trim()] = NormalizeValue(val);
                    }
                }

                doc.Barcodes.Add(bc);
            }
        }
        else if (existing is not null)
        {
            doc.Barcodes.AddRange(existing.Barcodes);
        }

        return doc;
    }

    private void EmitWarningsHeader(IReadOnlyList<string> warnings)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        var response = httpContextAccessor?.HttpContext?.Response;
        if (response is null || response.HasStarted)
        {
            return;
        }

        var merged = new List<string>();
        if (response.Headers.TryGetValue(WarningsHeaderName, out var existingRaw))
        {
            var rawText = existingRaw.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(rawText))
            {
                try
                {
                    var prev = JsonSerializer.Deserialize<List<string>>(rawText);
                    if (prev is not null)
                    {
                        merged.AddRange(prev);
                    }
                }
                catch (JsonException)
                {
                    // 忽略非 JSON 历史头值
                }
            }
        }

        foreach (var w in warnings)
        {
            if (!string.IsNullOrWhiteSpace(w) && !merged.Contains(w, StringComparer.Ordinal))
            {
                merged.Add(w);
            }
        }

        if (merged.Count > 0)
        {
            // 使用默认序列化（ASCII \uXXXX 转义），确保 HTTP 响应头不含非法非 ASCII 字符
            response.Headers[WarningsHeaderName] = JsonSerializer.Serialize(merged);
        }
    }

    private async Task<IParamSnapshot?> TryCreateParamSnapshotAsync(ISqlSugarClient db, CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("sys_param_def", false))
        {
            return null;
        }

        return await paramResolver.CreateSnapshotAsync(ct);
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

    private static DocAction ResolveStatusDocAction(string action)
        => action.Trim().ToLowerInvariant() switch
        {
            "confirm" => DocAction.Confirm,
            "unconfirm" => DocAction.Unconfirm,
            "audit" => DocAction.Audit,
            "unaudit" => DocAction.Unaudit,
            "reject" => DocAction.Reject,
            "close" => DocAction.Close,
            "reopen" => DocAction.Reopen,
            _ => throw new BizException($"不支持的状态流转操作 '{action}'", 400, 400)
        };

    private static DocAction ResolveCustomDocAction(string handler, string actionCode)
    {
        var candidate = !string.IsNullOrWhiteSpace(handler) ? handler.Trim() : actionCode.Trim();
        return candidate.ToLowerInvariant() switch
        {
            "execute" => DocAction.Execute,
            "unexecute" => DocAction.Unexecute,
            "confirm" or "builtin.flow.confirm" => DocAction.Confirm,
            "unconfirm" or "builtin.flow.unconfirm" => DocAction.Unconfirm,
            "audit" or "builtin.flow.audit" => DocAction.Audit,
            "unaudit" or "builtin.flow.unaudit" => DocAction.Unaudit,
            "reject" or "builtin.flow.reject" => DocAction.Reject,
            "close" or "builtin.flow.close" => DocAction.Close,
            "reopen" or "builtin.flow.reopen" => DocAction.Reopen,
            "revokeline" or "revoke_line" or "builtin.revokeline" => DocAction.RevokeLine,
            _ => throw new BizException($"单据数据源不支持操作 '{candidate}'", 400, 400)
        };
    }

    private static Dictionary<string, object?>? ConvertPayloadMap(IReadOnlyDictionary<string, JsonElement>? payload)
    {
        if (payload is null || payload.Count == 0)
        {
            return null;
        }

        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, el) in payload)
        {
            map[key] = ConvertJsonElement(el);
        }
        return map;
    }

    private static object? ConvertJsonElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when el.TryGetInt64(out var l) => l,
        JsonValueKind.Number when el.TryGetDecimal(out var d) => d,
        JsonValueKind.String => el.GetString(),
        _ => el.GetRawText()
    };

    private static string? ReadPayloadString(IReadOnlyDictionary<string, JsonElement>? payload, string key)
    {
        if (payload is null || !TryGetPayloadValue(payload, key, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => el.ToString()
        };
    }

    private static long? ReadPayloadLong(IReadOnlyDictionary<string, JsonElement>? payload, string key)
    {
        if (payload is null || !TryGetPayloadValue(payload, key, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetInt64(out var l) => l,
            JsonValueKind.String when long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl) => pl,
            _ => null
        };
    }

    private static int? ReadPayloadInt(IReadOnlyDictionary<string, JsonElement>? payload, string key)
    {
        if (payload is null || !TryGetPayloadValue(payload, key, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi) => pi,
            _ => null
        };
    }

    private static decimal? ReadPayloadDecimal(IReadOnlyDictionary<string, JsonElement>? payload, string key)
    {
        if (payload is null || !TryGetPayloadValue(payload, key, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetDecimal(out var d) => d,
            JsonValueKind.String when decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd) => pd,
            _ => null
        };
    }

    private static bool ReadPayloadBool(IReadOnlyDictionary<string, JsonElement>? payload, string key)
    {
        if (payload is null || !TryGetPayloadValue(payload, key, out var el))
        {
            return false;
        }

        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when el.TryGetInt64(out var l) => l != 0,
            JsonValueKind.String => string.Equals(el.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                                    || el.GetString()?.Trim() == "1",
            _ => false
        };
    }

    private static bool TryGetPayloadValue(
        IReadOnlyDictionary<string, JsonElement> payload,
        string key,
        out JsonElement value)
    {
        if (payload.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var kv in payload)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static object? NormalizeValue(object? val)
        => val is JsonElement je ? ConvertJsonElement(je) : val;

    private static string? ReadString(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => string.IsNullOrWhiteSpace(je.GetString()) ? null : je.GetString()!.Trim(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement je => je.ToString(),
            _ => Convert.ToString(val, CultureInfo.InvariantCulture)
        };
    }

    private static long? ReadNullableLong(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            long l => l,
            int i => i,
            decimal d when d == Math.Truncate(d) => Convert.ToInt64(d),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var jl) => jl,
            JsonElement { ValueKind: JsonValueKind.String } je when long.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl) => pl,
            string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl) => pl,
            _ => null
        };
    }

    private static int? ReadNullableInt(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            int i => i,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            decimal d when d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue => (int)d,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji) => ji,
            JsonElement { ValueKind: JsonValueKind.String } je when int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi) => pi,
            string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi) => pi,
            _ => null
        };
    }

    private static decimal? ReadNullableDecimal(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            decimal d => d,
            int i => i,
            long l => l,
            double dbl => Convert.ToDecimal(dbl, CultureInfo.InvariantCulture),
            float flt => Convert.ToDecimal(flt, CultureInfo.InvariantCulture),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDecimal(out var jd) => jd,
            JsonElement { ValueKind: JsonValueKind.String } je when decimal.TryParse(je.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd) => pd,
            string s when decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd) => pd,
            _ => null
        };
    }

    private static bool ReadBool(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return false;
        }

        return val switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var n) => n != 0,
            JsonElement { ValueKind: JsonValueKind.String } je => string.Equals(je.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || je.GetString()?.Trim() == "1",
            string s => string.Equals(s.Trim(), "true", StringComparison.OrdinalIgnoreCase) || s.Trim() == "1",
            _ => false
        };
    }
}
