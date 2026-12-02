using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.LowCode;

public sealed class Wp3CoreContractsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public async Task DbLockManager_SqliteFileConcurrency_ShouldSerializeWritesWithoutSqliteBusy()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_lock_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";
        var lockManager = new DbLockManager();

        try
        {
            using (var initDb = CreateSqliteClient(connStr))
            {
                await initDb.Ado.ExecuteCommandAsync(
                    "CREATE TABLE counter_test (id INTEGER PRIMARY KEY, val INTEGER NOT NULL);");
                await initDb.Ado.ExecuteCommandAsync(
                    "INSERT INTO counter_test (id, val) VALUES (1, 0);");
            }

            const int workerCount = 20;
            var tasks = Enumerable.Range(0, workerCount).Select(_ => Task.Run(async () =>
            {
                using var db = CreateSqliteClient(connStr);
                await lockManager.ExecuteImmediateAsync(db, async () =>
                {
                    var current = await db.Ado.GetIntAsync("SELECT val FROM counter_test WHERE id = 1");
                    await Task.Delay(5);
                    await db.Ado.ExecuteCommandAsync(
                        "UPDATE counter_test SET val = @next WHERE id = 1",
                        new[] { new SugarParameter("@next", current + 1) });
                });
            }));

            await Task.WhenAll(tasks);

            using var verifyDb = CreateSqliteClient(connStr);
            var finalValue = await verifyDb.Ado.GetIntAsync("SELECT val FROM counter_test WHERE id = 1");
            finalValue.Should().Be(workerCount);
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    [Fact]
    public async Task DbLockManager_ExecuteImmediateAsync_ShouldSupportReturnValueNestedScopeAndRollback()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_lock_tx_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";
        var lockManager = new DbLockManager();

        try
        {
            using var db = CreateSqliteClient(connStr);
            await db.Ado.ExecuteCommandAsync(
                "CREATE TABLE tx_test (id INTEGER PRIMARY KEY, val INTEGER NOT NULL);");
            await db.Ado.ExecuteCommandAsync("INSERT INTO tx_test (id, val) VALUES (1, 10);");

            // 1. 带返回值重载 + 嵌套调用复用同一外层 BEGIN IMMEDIATE 事务
            var returned = await lockManager.ExecuteImmediateAsync(db, async () =>
            {
                await db.Ado.ExecuteCommandAsync("UPDATE tx_test SET val = 20 WHERE id = 1;");
                return await lockManager.ExecuteImmediateAsync(db, async () =>
                    await db.Ado.GetIntAsync("SELECT val FROM tx_test WHERE id = 1;"));
            });
            returned.Should().Be(20);

            // 2. 异常自动回滚
            var act = async () => await lockManager.ExecuteImmediateAsync(db, async () =>
            {
                await db.Ado.ExecuteCommandAsync("UPDATE tx_test SET val = 999 WHERE id = 1;");
                throw new BizException("模拟业务异常触发回滚", 422, 422);
            });

            await act.Should().ThrowAsync<BizException>();
            var afterRollback = await db.Ado.GetIntAsync("SELECT val FROM tx_test WHERE id = 1;");
            afterRollback.Should().Be(20);
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    [Fact]
    public void DbLockManager_OrderLockKeys_ShouldSortDeterministicallyAndDeduplicate()
    {
        var input = new (string ObjectType, string Id)[]
        {
            ("stock", "10"),
            ("doc_line", "200"),
            ("stock", "2"),
            ("doc_line", "200"),
            ("doc_line", "100"),
            ("", "999"),
            ("stock", " ")
        };

        var ordered = DbLockManager.OrderLockKeys(input);

        ordered.Should().Equal(
            ("doc_line", "100"),
            ("doc_line", "200"),
            ("stock", "10"),
            ("stock", "2"));
    }

    [Fact]
    public async Task GlobalExceptionMiddleware_ShouldSerializeBizExceptionDataPayloadWhenPresent()
    {
        var middleware = new GlobalExceptionMiddleware(
            _ => throw new BizException(
                "存在提示级规则未确认",
                422,
                422,
                new
                {
                    requireWarningAck = true,
                    warnings = new[]
                    {
                        new { ruleId = "r_warn_delivery", message = "交货日期紧迫" }
                    }
                }),
            NullLogger<GlobalExceptionMiddleware>.Instance);

        var httpContext = new DefaultHttpContext();
        using var responseStream = new MemoryStream();
        httpContext.Response.Body = responseStream;

        using (TraceContext.BeginScope("4bf92f3577b34da6a3ce929d0e0e4736"))
        {
            await middleware.InvokeAsync(httpContext);
        }

        httpContext.Response.StatusCode.Should().Be(422);
        responseStream.Position = 0;
        using var doc = await JsonDocument.ParseAsync(responseStream);
        var root = doc.RootElement;

        root.GetProperty("code").GetInt32().Should().Be(422);
        root.GetProperty("message").GetString().Should().Be("存在提示级规则未确认");
        root.GetProperty("traceId").GetString().Should().Be("4bf92f3577b34da6a3ce929d0e0e4736");
        root.GetProperty("data").GetProperty("requireWarningAck").GetBoolean().Should().BeTrue();
        root.GetProperty("data").GetProperty("warnings")[0].GetProperty("ruleId").GetString()
            .Should().Be("r_warn_delivery");

        // 保留原有 3 参数构造与无 DataPayload 行为
        var legacyEx = new BizException("普通业务错误");
        legacyEx.Code.Should().Be(400);
        legacyEx.HttpStatusCode.Should().Be(400);
        legacyEx.DataPayload.Should().BeNull();
    }

    [Fact]
    public void PageActionsJsonConverter_ShouldRoundTripLegacyAndCanonicalFormatsAndWp3Fields()
    {
        const string legacyJson =
            """
            {
              "basic": {
                "code": "po_order",
                "name": "采购订单",
                "category": "source",
                "storage": "system",
                "systemSource": "demo_order",
                "layout": "masterDetail",
                "audit": "confirmAudit",
                "autoAudit": { "param": "po.auto_audit" },
                "openMode": "drawer",
                "progress": { "done": { ">=": [{ "var": "done" }, { "var": "plan" }] } }
              },
              "header": {
                "columns": 2,
                "fields": [
                  {
                    "code": "order_no",
                    "label": "订单号",
                    "dataType": "string",
                    "control": "serial",
                    "form": { "span": 1, "readonly": true }
                  }
                ]
              },
              "details": [
                {
                  "code": "lines",
                  "title": "明细",
                  "kind": "record",
                  "blankRow": false,
                  "fields": [
                    { "code": "qty", "label": "数量", "dataType": "decimal", "control": "decimal", "slot": "done" }
                  ]
                }
              ],
              "statusFields": [
                {
                  "code": "prod_status",
                  "label": "生产状态",
                  "initial": "pending",
                  "values": [
                    { "code": "pending", "label": "待生产", "color": "default" },
                    { "code": "running", "label": "生产中", "color": "processing" }
                  ],
                  "transitions": [
                    { "from": ["pending"], "to": "running", "by": { "action": "start_prod" } }
                  ]
                }
              ],
              "actions": {
                "builtin": {
                  "add": true,
                  "edit": true,
                  "delete": false,
                  "import": false,
                  "export": true,
                  "print": true,
                  "confirm": true,
                  "audit": true
                },
                "custom": [
                  {
                    "code": "close_order",
                    "label": "关闭订单",
                    "position": "toolbar",
                    "handler": "CloseOrderHandler",
                    "multiple": true,
                    "standalone": true
                  }
                ]
              },
              "rules": [
                {
                  "id": "r_link",
                  "type": "requireLinked",
                  "scope": { "detail": "lines" },
                  "field": "qty",
                  "level": "warn",
                  "stages": ["audit", "save"],
                  "linked": { "page": "iqc_order", "status": "audited", "direction": "up" },
                  "logic": { ">": [{ "var": "qty" }, 0] },
                  "message": "必须关联已审核检验单"
                }
              ]
            }
            """;

        var config = JsonSerializer.Deserialize<PageConfig>(legacyJson, JsonOptions)!;

        // 新字段校验
        config.Basic.Category.Should().Be("source");
        config.Basic.Storage.Should().Be("system");
        config.Basic.SystemSource.Should().Be("demo_order");
        config.Basic.AutoAudit.Should().NotBeNull();
        config.Basic.Progress?.Done.Should().NotBeNull();
        config.Header.Fields[0].Form?.Readonly.Should().BeTrue();
        config.Details[0].Kind.Should().Be("record");
        config.Details[0].BlankRow.Should().BeFalse();
        config.Details[0].Fields[0].Slot.Should().Be("done");
        config.StatusFields.Should().ContainSingle(s => s.Code == "prod_status");
        config.Rules.Should().ContainSingle(r => r.Type == "requireLinked" && r.Level == "warn" && r.Field == "qty");
        config.Rules![0].Stages.Should().Equal("audit", "save");
        config.Rules![0].Linked!.Page.Should().Be("iqc_order");

        // 向后兼容投影校验
        config.Actions.Builtin.Should().NotBeNull();
        config.Actions.Builtin!.Add.Should().BeTrue();
        config.Actions.Builtin.Delete.Should().BeFalse();
        config.Actions.Builtin.Confirm.Should().BeTrue();
        config.Actions.Builtin.Audit.Should().BeTrue();
        config.Actions.Custom.Should().ContainSingle(c => c.Code == "close_order" && c.Standalone && c.Multiple == true);

        // 序列化始终输出标准 PageAction[] 数组
        var canonicalJson = JsonSerializer.Serialize(config, JsonOptions);
        using var serializedDoc = JsonDocument.Parse(canonicalJson);
        serializedDoc.RootElement.GetProperty("actions").ValueKind.Should().Be(JsonValueKind.Array);

        // 再次反序列化标准 PageAction[] 数组应保持完全一致
        var roundTripped = JsonSerializer.Deserialize<PageConfig>(canonicalJson, JsonOptions)!;
        roundTripped.Actions.Count.Should().Be(config.Actions.Count);
        roundTripped.Actions.Builtin!.Delete.Should().BeFalse();
        roundTripped.Actions.Builtin.Audit.Should().BeTrue();
        roundTripped.Actions.Custom.Should().ContainSingle(c => c.Code == "close_order" && c.Standalone);
    }

    [Fact]
    public async Task PageActionMigrator_MigrateAsync_ShouldConvertLegacyConfigsAndBeIdempotent()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_mig_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";

        try
        {
            using var db = CreateSqliteClient(connStr);
            db.CodeFirst.InitTables(typeof(LcPage), typeof(LcPageVersion));

            var legacyConfigJson =
                """
                {
                  "basic": { "code": "legacy_doc", "name": "旧单据", "layout": "masterDetail", "audit": "confirmAudit", "openMode": "drawer" },
                  "header": { "columns": 2, "fields": [] },
                  "details": [{ "code": "items", "title": "明细", "fields": [], "allowAdd": true, "allowDelete": true }],
                  "actions": {
                    "builtin": { "add": true, "edit": true, "delete": true, "import": true, "export": false, "print": true, "confirm": true, "audit": true },
                    "custom": [{ "code": "urgent", "label": "加急", "handler": "mark_urgent", "multiple": false, "standalone": true }]
                  }
                }
                """;

            var canonicalExisting = PageActionMigrator.ConvertLegacyToCanonical(
                new PageActionsConfig { Builtin = new BuiltinActionsConfig(), Custom = [] },
                "none");
            var alreadyMigratedCfg = new PageConfig
            {
                Basic = new PageBasicConfig { Code = "modern_doc", Name = "新单据" },
                Header = new PageHeaderConfig { Fields = [] },
                Details = [new DetailTableConfig { Code = "lines", Title = "明细", Kind = "edit", BlankRow = true }],
                Actions = canonicalExisting
            };
            var alreadyMigratedJson = JsonSerializer.Serialize(alreadyMigratedCfg, JsonOptions);

            var now = DateTime.UtcNow;
            await db.Insertable(new List<LcPage>
            {
                new()
                {
                    Id = 1001,
                    TenantId = 1,
                    Code = "legacy_doc",
                    Name = "旧单据",
                    Status = LcPageStatus.Published,
                    DraftJson = legacyConfigJson,
                    PublishedVersion = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new()
                {
                    Id = 1002,
                    TenantId = 1,
                    Code = "modern_doc",
                    Name = "新单据",
                    Status = LcPageStatus.Draft,
                    DraftJson = alreadyMigratedJson,
                    CreatedAt = now,
                    UpdatedAt = now
                }
            }).ExecuteCommandAsync();

            await db.Insertable(new LcPageVersion
            {
                Id = 2001,
                TenantId = 1,
                PageId = 1001,
                Version = 1,
                ConfigJson = legacyConfigJson,
                DdlJson = "[]",
                PublishedBy = 1,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            var firstRunUpdated = await PageActionMigrator.MigrateAsync(db);
            firstRunUpdated.Should().Be(2);

            var migratedPage = await db.Queryable<LcPage>().Where(p => p.Id == 1001).FirstAsync();
            var migratedVersion = await db.Queryable<LcPageVersion>().Where(v => v.Id == 2001).FirstAsync();

            foreach (var json in new[] { migratedPage.DraftJson, migratedVersion.ConfigJson })
            {
                using var doc = JsonDocument.Parse(json);
                doc.RootElement.GetProperty("actions").ValueKind.Should().Be(JsonValueKind.Array);
                doc.RootElement.GetProperty("basic").GetProperty("category").GetString().Should().Be("business");
                doc.RootElement.GetProperty("basic").GetProperty("storage").GetString().Should().Be("auto");
                doc.RootElement.GetProperty("details")[0].GetProperty("kind").GetString().Should().Be("edit");
                doc.RootElement.GetProperty("details")[0].GetProperty("blankRow").GetBoolean().Should().BeTrue();

                var parsed = JsonSerializer.Deserialize<PageConfig>(json, JsonOptions)!;
                parsed.Actions.Should().Contain(a => a.Handler == "builtin.flow.confirm" && a.Enabled);
                parsed.Actions.Should().Contain(a => a.Handler == "builtin.hold" && a.Enabled);
                parsed.Actions.Custom.Should().ContainSingle(c => c.Code == "urgent" && c.Standalone);
            }

            // 二次迁移必须完全幂等：0 变更
            var secondRunUpdated = await PageActionMigrator.MigrateAsync(db);
            secondRunUpdated.Should().Be(0);
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    [Fact]
    public async Task DemoOrderSystemPageSource_RegistryAndWriter_ShouldEnforceMetadataAndGates()
    {
        var source = new DemoOrderSystemPageSource();
        var writer = new DemoOrderSystemPageWriter();
        var registry = new SystemPageSourceRegistry([source], [writer]);
        var controller = new SystemPageSourcesController(registry);

        // 1. 元数据声明完整性
        source.Code.Should().Be("demo_order");
        source.HeaderTable.Should().Be("sys_demo_order");
        source.DetailTables.Should().ContainSingle(d => d.Code == "lines" && d.PhysicalTable == "sys_demo_order_line");
        source.HeaderFields.Select(f => f.Code).Should().Contain(["order_no", "customer_name", "remark"]);
        source.DetailFieldsByTable["lines"].Select(f => f.Code).Should().Contain(["item_name", "qty", "unit_price", "amount"]);
        source.AllowedActions.Should().Contain(["builtin.new", "builtin.flow.confirm", "builtin.flow.audit", "builtin.hold"]);
        source.StatusFields.Should().Contain("doc_status");
        source.FilterableFields.Should().Contain(["order_no", "customer_name"]);
        source.SortableFields.Should().Contain(["order_no", "customer_name"]);

        registry.GetSource("demo_order").Should().BeSameAs(source);
        registry.GetWriter("demo_order").Should().BeSameAs(writer);
        controller.GetAll().Data.Should().ContainSingle(d => d.Code == "demo_order");

        // 2. Writer 基础事务写入、领域门禁与状态流转
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_demo_order_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";
        try
        {
            using var db = CreateSqliteClient(connStr);
            db.CodeFirst.InitTables(typeof(SysDemoOrder), typeof(SysDemoOrderLine));

            var pageConfig = new PageConfig
            {
                Basic = new PageBasicConfig { Code = "demo_order", Name = "示例订单", Storage = "system", SystemSource = "demo_order" }
            };

            var invalidCtx = new SystemWriteContext
            {
                PageCode = "demo_order",
                SourceCode = "demo_order",
                TenantId = 1,
                UserId = 10,
                IsUpdate = false,
                Config = pageConfig,
                Db = db,
                HeaderValues = new Dictionary<string, object?> { ["customer_name"] = "" },
                DetailRows = new Dictionary<string, List<Dictionary<string, object?>>>()
            };
            var gateAct = async () => await writer.SaveAsync(invalidCtx);
            await gateAct.Should().ThrowAsync<BizException>();

            var validCtx = new SystemWriteContext
            {
                PageCode = "demo_order",
                SourceCode = "demo_order",
                TenantId = 1,
                UserId = 10,
                IsUpdate = false,
                Config = pageConfig,
                Db = db,
                HeaderValues = new Dictionary<string, object?>
                {
                    ["order_no"] = "DO20261130001",
                    ["customer_name"] = "测试客户",
                    ["remark"] = "首单"
                },
                DetailRows = new Dictionary<string, List<Dictionary<string, object?>>>
                {
                    ["lines"] =
                    [
                        new Dictionary<string, object?> { ["item_name"] = "铝材", ["qty"] = 3m, ["unit_price"] = 12.5m }
                    ]
                }
            };

            var savedId = await writer.SaveAsync(validCtx);
            savedId.Should().BeGreaterThan(0);

            var order = await db.Queryable<SysDemoOrder>().Where(o => o.Id == savedId).FirstAsync();
            var orderLines = await db.Queryable<SysDemoOrderLine>().Where(l => l.HeaderId == savedId).ToListAsync();
            order.OrderNo.Should().Be("DO20261130001");
            order.DocStatus.Should().Be(0);
            orderLines.Should().ContainSingle(l => l.Amount == 37.50m);

            await writer.ChangeStatusAsync(new SystemStatusContext
            {
                PageCode = "demo_order",
                SourceCode = "demo_order",
                TenantId = 1,
                UserId = 10,
                Action = "confirm",
                Config = pageConfig,
                Db = db,
                Ids = [savedId],
                Records = []
            });

            var confirmed = await db.Queryable<SysDemoOrder>().Where(o => o.Id == savedId).FirstAsync();
            confirmed.DocStatus.Should().Be(1);
            confirmed.ConfirmedBy.Should().Be(10);
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    [Fact]
    public void RuleEngineContracts_ShouldConvertBetweenViolationAndIssue()
    {
        var evalCtx = new RuleEvalContext
        {
            Header = new Dictionary<string, object?> { ["order_no"] = "PO-1" },
            Today = new DateOnly(2026, 11, 30)
        };
        evalCtx.Header["order_no"].Should().Be("PO-1");

        var linkedReq = new RuleLinkedCheckRequest(
            "r_linked",
            "in_stock",
            101,
            "lines",
            202,
            new RequireLinkedConfig { Page = "iqc_order", Status = "audited", Direction = "up" },
            "audit");
        linkedReq.Linked.Page.Should().Be("iqc_order");

        var legacyViolation = new RuleValidationViolation("r1", "必须填写", "header", null, null, "remark");
        var issue = RuleValidationIssue.FromViolation(legacyViolation, "warn", "remark");
        issue.Level.Should().Be("warn");
        issue.Field.Should().Be("remark");
        issue.ToViolation().Should().Be(legacyViolation);
    }

    [Fact]
    public async Task PageLookupEnhancementMigrator_MigrateAsync_ShouldEnhanceMissingDefaultsAndStayIdempotent()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_lookup_mig_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";

        try
        {
            using var db = CreateSqliteClient(connStr);
            DatabaseInitializer.Initialize(db);

            var legacyDraft = """
            {
              "basic": { "code": "pur_receipt", "name": "采购入库单", "category": "business", "storage": "system", "layout": "masterDetail", "audit": "confirmAudit", "openMode": "drawer" },
              "header": {
                "columns": 2,
                "fields": [
                  { "code": "warehouse_id", "label": "仓库", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_warehouse", "valueField": "id", "labelField": "name" } }
                ]
              },
              "details": [
                {
                  "code": "lines",
                  "title": "单据明细",
                  "kind": "edit",
                  "allowAdd": true,
                  "allowDelete": true,
                  "fields": [
                    { "code": "material_id", "label": "物料", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_material", "valueField": "id", "labelField": "name" } },
                    { "code": "custom_material_id", "label": "备选物料", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_material", "valueField": "id", "labelField": "name", "displayColumns": ["code", "remark"] } },
                    { "code": "uom_id", "label": "单位", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_uom", "valueField": "id", "labelField": "name" } },
                    { "code": "warehouse_id", "label": "仓库", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_warehouse", "valueField": "id", "labelField": "name" } },
                    { "code": "location_id", "label": "库位", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_location", "valueField": "id", "labelField": "name" } }
                  ]
                }
              ],
              "actions": []
            }
            """;

            var legacyThreeColDraft = legacyDraft.Replace(
                """{ "code": "material_id", "label": "物料", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_material", "valueField": "id", "labelField": "name" } }""",
                """{ "code": "material_id", "label": "物料", "dataType": "string", "control": "lookup", "source": { "type": "page", "pageCode": "md_material", "valueField": "id", "labelField": "name", "displayColumns": ["code", "spec", "control_type"] } }""");

            var now = DateTime.UtcNow;
            await db.Insertable(new List<LcPage>
            {
                new()
                {
                    Id = 3001,
                    TenantId = 1,
                    Code = "pur_receipt",
                    Name = "采购入库单",
                    Status = LcPageStatus.Published,
                    PublishedVersion = 1,
                    DraftJson = legacyDraft,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new()
                {
                    Id = 3002,
                    TenantId = 1,
                    Code = "pur_order",
                    Name = "采购订单",
                    Status = LcPageStatus.Draft,
                    DraftJson = legacyThreeColDraft,
                    CreatedAt = now,
                    UpdatedAt = now
                }
            }).ExecuteCommandAsync();
            await db.Insertable(new LcPageVersion
            {
                Id = 4001,
                TenantId = 1,
                PageId = 3001,
                Version = 1,
                ConfigJson = legacyDraft,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            var firstRun = await PageLookupEnhancementMigrator.MigrateAsync(db);
            firstRun.Should().Be(3);

            var page = await db.Queryable<LcPage>().Where(p => p.Id == 3001).FirstAsync();
            var cfg = JsonSerializer.Deserialize<PageConfig>(page.DraftJson, JsonOptions)!;
            var lines = cfg.Details[0].Fields;
            var matField = lines.First(f => f.Code == "material_id");
            matField.Source!.DisplayColumns.Should().Equal(["code", "name", "spec", "control_type"]);
            matField.Source.Fill.Should().NotBeNull();
            matField.Source.Fill!.Value.GetProperty("uom_id").GetString().Should().Be("stock_uom_id");

            var customMatField = lines.First(f => f.Code == "custom_material_id");
            customMatField.Source!.DisplayColumns.Should().Equal(["code", "remark"]);

            var poPage = await db.Queryable<LcPage>().Where(p => p.Id == 3002).FirstAsync();
            var poCfg = JsonSerializer.Deserialize<PageConfig>(poPage.DraftJson, JsonOptions)!;
            var poMatField = poCfg.Details[0].Fields.First(f => f.Code == "material_id");
            poMatField.Source!.DisplayColumns.Should().Equal(["code", "name", "spec", "control_type"]);

            var locField = lines.First(f => f.Code == "location_id");
            locField.Source!.Params.Should().NotBeNull();
            locField.Source.Params!.Value.GetProperty("warehouse_id").GetString().Should().Be("{{warehouse_id}}");

            // 二次运行严格幂等
            var secondRun = await PageLookupEnhancementMigrator.MigrateAsync(db);
            secondRun.Should().Be(0);
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    private static SqlSugarClient CreateSqliteClient(string connectionString)
        => new(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = connectionString,
            IsAutoCloseConnection = true,
            InitKeyType = InitKeyType.Attribute
        });

    private static void TryDeleteSqliteFiles(string dbPath)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            var target = dbPath + suffix;
            if (!File.Exists(target))
            {
                continue;
            }

            try
            {
                File.Delete(target);
            }
            catch
            {
                // Ignore transient Windows file handle release timing
            }
        }
    }
}
