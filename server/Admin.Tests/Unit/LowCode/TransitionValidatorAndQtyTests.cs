using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.System.Params;
using Admin.Server.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using SqlSugar;
using Xunit;
using DbType = SqlSugar.DbType;

namespace Admin.Tests.Unit.LowCode;

public sealed class TransitionValidatorAndQtyTests
{
    private static Dictionary<string, PageConfig> BuildSamplePages()
    {
        return new Dictionary<string, PageConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["po"] = CreatePage("po", "采购订单",
                ("qty", "plan"),
                ("received_qty", "done"),
                ("returned_qty", "returned")),
            ["receipt"] = CreatePage("receipt", "暂收单",
                ("qty", "plan"),
                ("inspected_qty", "done"),
                ("in_qty", "done")),
            ["iqc"] = CreatePage("iqc", "来料检验单",
                ("qty", "plan"),
                ("ok_qty", "ok"),
                ("ng_qty", "ng"),
                ("in_qty", "done")),
            ["stock_in"] = CreatePage("stock_in", "采购入库单",
                ("qty", "plan")),
            ["extra_stock_in"] = CreatePage("extra_stock_in", "超收单",
                ("qty", "plan"))
        };
    }

    private static PageConfig CreatePage(string code, string name, params (string FieldCode, string? Slot)[] lineFields)
    {
        var fields = lineFields.Select(f => new FieldConfig
        {
            Code = f.FieldCode,
            Label = f.FieldCode,
            DataType = "decimal",
            Precision = 18,
            Scale = 4,
            Control = "decimal",
            Slot = f.Slot
        }).ToList();

        return new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = code,
                Name = name,
                Category = "business",
                Storage = "auto",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig
                    {
                        Code = "doc_no",
                        Label = "单号",
                        DataType = "string",
                        Length = 64,
                        Control = "serial"
                    },
                    new FieldConfig
                    {
                        Code = "doc_date",
                        Label = "单据日期",
                        DataType = "date",
                        Control = "date"
                    }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "明细",
                    Kind = "edit",
                    Fields = fields
                }
            ]
        };
    }

    private static TransitionRuleConfig CreateRule(
        string code,
        string sourcePage,
        string targetPage,
        string triggerMode = "manualPull",
        string? triggerOn = null,
        string? pool = null)
    {
        return new TransitionRuleConfig
        {
            Code = code,
            Name = code,
            Enabled = true,
            Sources = [new TransitionEndpointRef { Page = sourcePage, Detail = "lines" }],
            Target = new TransitionTargetRef { Page = targetPage, Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
            Pool = pool,
            Trigger = new TransitionTriggerSpec
            {
                Mode = triggerMode,
                On = triggerMode == "autoPush" ? (triggerOn ?? "audited") : triggerOn,
                DateField = triggerMode == "schedule" ? "doc_date" : null,
                AfterDays = triggerMode == "schedule" ? 30 : null
            },
            RequireSourceStatus = "audited",
            TargetStatus = "draft",
            OnIncomplete = "fail",
            OverLimit = new TransitionOverLimitSpec { Mode = "forbid" }
        };
    }

    [Fact]
    public void Validate_ShouldRejectMultiNodeAutoPushCycleWith422()
    {
        var pages = BuildSamplePages();
        var existing = new List<TransitionRuleConfig>
        {
            CreateRule("po_to_receipt", "po", "receipt", "autoPush", "audited"),
            CreateRule("receipt_to_iqc", "receipt", "iqc", "autoPush", "audited")
        };

        // 形成闭环：po -> receipt -> iqc -> po
        var cyclicRule = CreateRule("iqc_to_po", "iqc", "po", "autoPush", "audited");

        var act = () => TransitionRuleValidator.ValidateAndThrow(cyclicRule, pages, existing);

        var ex = act.Should().Throw<BizException>().Which;
        ex.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        ex.Message.Should().Contain("流转规则存在循环触发链路");
        ex.Message.Should().Contain("iqc -> po -> receipt -> iqc");
    }

    [Fact]
    public void Validate_SelfLoopRequiresBothMaxTimesAndCondition()
    {
        var pages = BuildSamplePages();

        // 1. 缺少 maxTimes 与 condition -> 拒绝 422
        var missingBoth = CreateRule("iqc_recheck_1", "iqc", "iqc", "autoPush", "audited");
        var ex1 = FluentActions.Invoking(() => TransitionRuleValidator.ValidateAndThrow(missingBoth, pages, []))
            .Should().Throw<BizException>().Which;
        ex1.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);

        // 2. 有 maxTimes 但无 condition -> 拒绝 422
        var missingCond = CreateRule("iqc_recheck_2", "iqc", "iqc", "autoPush", "audited");
        missingCond.MaxTimes = 3;
        var ex2 = FluentActions.Invoking(() => TransitionRuleValidator.ValidateAndThrow(missingCond, pages, []))
            .Should().Throw<BizException>().Which;
        ex2.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);

        // 3. 显式配置 maxTimes > 0 且存在终止 condition -> 允许保存
        var validSelfLoop = CreateRule("iqc_recheck_ok", "iqc", "iqc", "autoPush", "audited");
        validSelfLoop.MaxTimes = 3;
        validSelfLoop.Condition = JsonDocument.Parse("{\"==\":[{\"var\":\"head.result\"},\"ng\"]}").RootElement;
        FluentActions.Invoking(() => TransitionRuleValidator.ValidateAndThrow(validSelfLoop, pages, []))
            .Should().NotThrow();
    }

    [Fact]
    public void Validate_UniqueWriterConflictShouldRejectUnlessSamePoolAndAddOp()
    {
        var pages = BuildSamplePages();

        var existingRule = CreateRule("receipt_to_stock", "receipt", "stock_in");
        existingRule.Writebacks =
        [
            new TransitionWritebackSpec
            {
                Page = "receipt",
                Detail = "lines",
                Field = "in_qty",
                Via = "source",
                Op = "add",
                From = "plan",
                On = "audited"
            }
        ];

        // 1. 无共享池的另一条规则写同一字段 -> 422 拒绝
        var conflictingRule = CreateRule("iqc_to_stock", "iqc", "stock_in");
        conflictingRule.Writebacks =
        [
            new TransitionWritebackSpec
            {
                Page = "receipt",
                Detail = "lines",
                Field = "in_qty",
                Via = "origin:receipt",
                Op = "add",
                From = "plan",
                On = "audited"
            }
        ];

        var ex = FluentActions.Invoking(() => TransitionRuleValidator.ValidateAndThrow(conflictingRule, pages, [existingRule]))
            .Should().Throw<BizException>().Which;
        ex.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        ex.Message.Should().Contain("禁止多个规则重复写入");
        ex.Message.Should().Contain("receipt_to_stock");

        // 2. 同非空 Pool 且双方都是 add 操作 -> 允许共同累加
        existingRule.Pool = "receipt_in_pool";
        conflictingRule.Pool = "receipt_in_pool";
        FluentActions.Invoking(() => TransitionRuleValidator.ValidateAndThrow(conflictingRule, pages, [existingRule]))
            .Should().NotThrow();

        // 3. 虽同 Pool 但一方为 set 操作 -> 仍拒绝 422
        conflictingRule.Writebacks[0].Op = "set";
        var exSet = FluentActions.Invoking(() => TransitionRuleValidator.ValidateAndThrow(conflictingRule, pages, [existingRule]))
            .Should().Throw<BizException>().Which;
        exSet.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
    }

    [Fact]
    public void CalculateRemaining_ShouldNotDoubleCountWritebackAndReleaseOnInactive()
    {
        var pages = BuildSamplePages();
        var poFields = pages["po"].Details[0].Fields;
        var rule = CreateRule("po_to_receipt", "po", "receipt");
        rule.Remaining = new TransitionRemainingFormula
        {
            Plus = ["plan", "returned"],
            Minus = ["done"]
        };

        // 1. 来源行初始：plan=100, returned=10, done=0 => BaseRemaining=110
        //    目标暂收单 A（草稿）引用 30 => Remaining 立即扣减为 80
        var draftLinkA = new LcDocLink
        {
            Id = 1,
            FromPage = "po",
            FromId = 1001,
            FromLineId = 2001,
            ToPage = "receipt",
            ToId = 3001,
            ToLineId = 4001,
            Qty = 30m,
            RuleCode = "po_to_receipt",
            Action = "pull",
            IsActive = true
        };

        var rowBeforeAudit = new Dictionary<string, object?>
        {
            ["qty"] = 100m,
            ["returned_qty"] = 10m,
            ["received_qty"] = 0m
        };

        var calc1 = TransitionQuantityEngine.CalculateRemaining(
            rule.Remaining, rowBeforeAudit, poFields, [draftLinkA], [], rule);
        calc1.BaseRemaining.Should().Be(110m);
        calc1.UnwrittenLinkedQty.Should().Be(30m);
        calc1.Remaining.Should().Be(80m);

        // 2. 目标暂收单 A 审核后回写 received_qty += 30，此时 done=30，且 writeback_log 记录净回写 30
        //    同时目标暂收单 B（草稿）新引用 20 => 不重复扣减 A 的 30，仅扣减未回写的 B 的 20 => Remaining = 60
        var draftLinkB = new LcDocLink
        {
            Id = 2,
            FromPage = "po",
            FromId = 1001,
            FromLineId = 2001,
            ToPage = "receipt",
            ToId = 3002,
            ToLineId = 4002,
            Qty = 20m,
            RuleCode = "po_to_receipt",
            Action = "pull",
            IsActive = true
        };
        var wbLogA = new LcWritebackLog
        {
            Id = 10,
            RuleCode = "po_to_receipt",
            TargetPage = "receipt",
            TargetId = 3001,
            TargetLineId = 4001,
            WritebackPage = "po",
            WritebackDetail = "lines",
            WritebackRecordId = 1001,
            WritebackLineId = 2001,
            WritebackField = "received_qty",
            Op = "add",
            DeltaQty = 30m,
            OldValue = 0m,
            NewValue = 30m,
            IsReversal = false
        };
        var rowAfterAuditA = new Dictionary<string, object?>
        {
            ["qty"] = 100m,
            ["returned_qty"] = 10m,
            ["received_qty"] = 30m
        };

        var calc2 = TransitionQuantityEngine.CalculateRemaining(
            rule.Remaining, rowAfterAuditA, poFields, [draftLinkA, draftLinkB], [wbLogA], rule);
        calc2.BaseRemaining.Should().Be(80m);
        calc2.TotalActiveLinkedQty.Should().Be(50m);
        calc2.NetWrittenBackToMinus.Should().Be(30m);
        calc2.UnwrittenLinkedQty.Should().Be(20m);
        calc2.Remaining.Should().Be(60m);

        // 3. 目标暂收单 B 删除/删行置 IsActive=false => 立即释放 20 => Remaining 恢复 80
        draftLinkB.IsActive = false;
        var calc3 = TransitionQuantityEngine.CalculateRemaining(
            rule.Remaining, rowAfterAuditA, poFields, [draftLinkA, draftLinkB], [wbLogA], rule);
        calc3.Remaining.Should().Be(80m);
    }

    [Fact]
    public void CalculateRemaining_ShouldMergePoolLinksAndTakeMinLimits()
    {
        var pages = BuildSamplePages();
        var receiptFields = pages["receipt"].Details[0].Fields;

        var ruleDirectIn = CreateRule("receipt_to_stock", "receipt", "stock_in", pool: "receipt_in");
        var ruleIqcIn = CreateRule("iqc_to_stock", "iqc", "stock_in", pool: "receipt_in");

        var receiptRow = new Dictionary<string, object?>
        {
            ["qty"] = 100m,
            ["in_qty"] = 0m
        };

        var links = new List<LcDocLink>
        {
            new() { Id = 1, FromPage = "receipt", FromId = 10, FromLineId = 101, ToPage = "stock_in", ToId = 20, Qty = 40m, RuleCode = "receipt_to_stock", IsActive = true },
            new() { Id = 2, FromPage = "receipt", FromId = 10, FromLineId = 101, ToPage = "stock_in", ToId = 21, Qty = 25m, RuleCode = "iqc_to_stock", IsActive = true },
            new() { Id = 3, FromPage = "receipt", FromId = 10, FromLineId = 101, ToPage = "other", ToId = 22, Qty = 99m, RuleCode = "unrelated_rule", IsActive = true }
        };

        var calc = TransitionQuantityEngine.CalculateRemaining(
            ruleDirectIn.Remaining,
            receiptRow,
            receiptFields,
            links,
            [],
            ruleDirectIn,
            poolRuleCodes: [ruleDirectIn.Code, ruleIqcIn.Code]);

        // 同 pool 两条规则合并占用 40 + 25 = 65，无关规则 99 不计入 => 剩余 35
        calc.TotalActiveLinkedQty.Should().Be(65m);
        calc.Remaining.Should().Be(35m);

        // limits[] 取最小值
        var effective = TransitionQuantityEngine.ComputeEffectiveRemaining(calc.Remaining, [50m, 22m, 40m]);
        effective.Should().Be(22m);
    }

    [Fact]
    public void AllocateSequentially_ShouldAllocateInSelectionOrder()
    {
        var candidates = new List<AllocationCandidate>
        {
            new(SourceId: 1, SourceLineId: 11, RemainingQty: 30m, RowNo: 1),
            new(SourceId: 2, SourceLineId: 22, RemainingQty: 50m, RowNo: 2),
            new(SourceId: 3, SourceLineId: 33, RemainingQty: 40m, RowNo: 3)
        };

        var result = TransitionQuantityEngine.AllocateSequentially(candidates, 65m);
        result.TotalAllocated.Should().Be(65m);
        result.UnallocatedQty.Should().Be(0m);
        result.Lines.Select(l => l.AllocatedQty).Should().Equal(30m, 35m, 0m);

        var overResult = TransitionQuantityEngine.AllocateSequentially(candidates, 150m);
        overResult.TotalAllocated.Should().Be(120m);
        overResult.UnallocatedQty.Should().Be(30m);
        overResult.Lines.Select(l => l.AllocatedQty).Should().Equal(30m, 50m, 40m);
    }

    [Fact]
    public void EvaluateOverLimit_ShouldSupportAllFourModesAndParamSnapshot()
    {
        var rule = CreateRule("po_to_receipt", "po", "receipt");

        // 1. forbid
        rule.OverLimit = new TransitionOverLimitSpec { Mode = "forbid" };
        var forbidRes = TransitionQuantityEngine.EvaluateOverLimit(rule, 110m, 100m);
        forbidRes.IsAllowed.Should().BeFalse();
        forbidRes.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);

        // 2. allowPercent 固定比例（10% => 上限 110）
        rule.OverLimit = new TransitionOverLimitSpec
        {
            Mode = "allowPercent",
            Percent = JsonDocument.Parse("10").RootElement
        };
        TransitionQuantityEngine.EvaluateOverLimit(rule, 110m, 100m).IsAllowed.Should().BeTrue();
        TransitionQuantityEngine.EvaluateOverLimit(rule, 111m, 100m).IsAllowed.Should().BeFalse();

        // 3. allowPercent 动态参数 { "param": "inv.over_receive_pct" }
        rule.OverLimit = new TransitionOverLimitSpec
        {
            Mode = "allowPercent",
            Percent = JsonDocument.Parse("{\"param\":\"inv.over_receive_pct\"}").RootElement
        };
        var snapshot = new StubParamSnapshot(new Dictionary<string, string>
        {
            ["inv.over_receive_pct"] = "15"
        });
        var dynAllowed = TransitionQuantityEngine.EvaluateOverLimit(rule, 115m, 100m, snapshot);
        dynAllowed.IsAllowed.Should().BeTrue();
        dynAllowed.AllowedMaxQty.Should().Be(115m);
        TransitionQuantityEngine.EvaluateOverLimit(rule, 116m, 100m, snapshot).IsAllowed.Should().BeFalse();

        // 4. split 拆单模式
        rule.OverLimit = new TransitionOverLimitSpec { Mode = "split", ToPage = "extra_stock_in" };
        var splitRes = TransitionQuantityEngine.EvaluateOverLimit(rule, 120m, 100m);
        splitRes.IsAllowed.Should().BeTrue();
        splitRes.MainQty.Should().Be(100m);
        splitRes.SplitQty.Should().Be(20m);
        splitRes.SplitToPage.Should().Be("extra_stock_in");

        // 5. overrideWithReason 特批放行
        rule.OverLimit = new TransitionOverLimitSpec { Mode = "forbid" };
        rule.OverrideWithReason = true;

        var noPerm = TransitionQuantityEngine.EvaluateOverLimit(
            rule, 120m, 100m, hasOverridePermission: false, overrideReason: "紧急补货");
        noPerm.IsAllowed.Should().BeFalse();
        noPerm.HttpStatusCode.Should().Be(StatusCodes.Status403Forbidden);

        var noReason = TransitionQuantityEngine.EvaluateOverLimit(
            rule, 120m, 100m, hasOverridePermission: true, overrideReason: null);
        noReason.IsAllowed.Should().BeFalse();
        noReason.RequiresOverrideReason.Should().BeTrue();
        noReason.HttpStatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);

        var overrideOk = TransitionQuantityEngine.EvaluateOverLimit(
            rule, 120m, 100m, hasOverridePermission: true, overrideReason: "供应商多发且质检合格");
        overrideOk.IsAllowed.Should().BeTrue();
        overrideOk.UsedOverride.Should().BeTrue();
        overrideOk.MainQty.Should().Be(120m);
    }

    [Fact]
    public void FormatOccupiedMessage_ShouldProduceExactDetailText()
    {
        var msg = TransitionQuantityEngine.FormatOccupiedMessage(
            rowNo: 2,
            remaining: 30m,
            occupierName: "张三",
            occupiedAt: new DateTime(2026, 11, 30, 14, 5, 0, DateTimeKind.Unspecified),
            docNo: "RK2611300012",
            qty: 50m,
            actionVerb: "转");

        msg.Should().Be("第 2 行剩余可转 30，已被 张三 于 14:05 的 RK2611300012 引用 50");
    }

    [Fact]
    public async Task MigratorAndDefaultResolver_ShouldBeIdempotentAndResolveNull()
    {
        var dbName = $"transition_mig_{Guid.NewGuid():N}";
        var connStr = $"Data Source={dbName};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(connStr);
        await keepAlive.OpenAsync();

        var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = connStr,
            IsAutoCloseConnection = true,
            InitKeyType = InitKeyType.Attribute
        });

        DatabaseInitializer.Initialize(db);
        await TransitionSchemaMigrator.MigrateAsync(db);
        await TransitionSchemaMigrator.MigrateAsync(db); // 幂等二次执行不报错

        var docLinkCols = db.DbMaintenance.GetColumnInfosByTableName("lc_doc_link", false)
            .Select(c => c.DbColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        docLinkCols.Should().Contain("is_superseded");
        docLinkCols.Should().Contain("superseded_by_id");

        var resolver = new DefaultSceneDefaultResolver();
        var loc = await resolver.ResolveAsync(new SceneDefaultResolveContext("stock_in", "lines", "in_stock"));
        loc.Should().BeNull();
    }

    [Fact]
    public async Task ConfigServiceAndQuantityEngineDb_ShouldSupportCrudLimitsOriginAndOccupiedMsg()
    {
        var dbName = $"transition_e2e_{Guid.NewGuid():N}";
        var connStr = $"Data Source={dbName};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(connStr);
        await keepAlive.OpenAsync();

        var currentUser = new TestCurrentUser { UserId = 9001, TenantId = 1 };
        var currentTenant = new TenantContext();
        using var _tenantScope = currentTenant.Change(1);
        var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = connStr,
            IsAutoCloseConnection = true,
            InitKeyType = InitKeyType.Attribute
        });
        db.QueryFilter.AddTableFilter<ITenantScoped>(it => it.TenantId == 1);
        db.QueryFilter.AddTableFilter<ISoftDelete>(it => !it.IsDeleted);

        DatabaseInitializer.Initialize(db);
        await TransitionSchemaMigrator.MigrateAsync(db);

        var now = DateTime.UtcNow;
        var pages = BuildSamplePages();
        foreach (var (code, cfg) in pages)
        {
            var pageId = SnowFlakeSingle.Instance.NextId();
            var json = JsonSerializer.Serialize(cfg, AdminJsonOptions.Default);
            await db.Insertable(new LcPage
            {
                Id = pageId,
                TenantId = 1,
                Code = code,
                Name = cfg.Basic.Name,
                Status = LcPageStatus.Published,
                PublishedVersion = 1,
                DraftJson = json,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
            await db.Insertable(new LcPageVersion
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = 1,
                PageId = pageId,
                Version = 1,
                ConfigJson = json,
                DdlJson = "[]",
                PublishedBy = 9001,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
        }

        // 创建物理表 lc_receipt_lines & lc_stock_in（用于 origin:receipt 与单号解析）
        await db.Ado.ExecuteCommandAsync("""
            CREATE TABLE "lc_receipt_lines" ("id" INTEGER PRIMARY KEY, "tenant_id" INTEGER NOT NULL, "is_deleted" INTEGER NOT NULL DEFAULT 0, "qty" REAL NOT NULL DEFAULT 0, "in_qty" REAL NOT NULL DEFAULT 0);
            INSERT INTO "lc_receipt_lines" ("id", "tenant_id", "is_deleted", "qty", "in_qty") VALUES (501, 1, 0, 50, 10);
            CREATE TABLE "lc_stock_in" ("id" INTEGER PRIMARY KEY, "tenant_id" INTEGER NOT NULL, "is_deleted" INTEGER NOT NULL DEFAULT 0, "doc_no" TEXT);
            INSERT INTO "lc_stock_in" ("id", "tenant_id", "is_deleted", "doc_no") VALUES (801, 1, 0, 'RK2611300012');
            """);

        await db.Insertable(new Admin.Server.Features.System.Users.Entities.SysUser
        {
            Id = 9001,
            TenantId = 1,
            OrgId = 1,
            Account = "zhangsan",
            Name = "张三",
            PasswordHash = "x",
            Status = 1,
            CreatedAt = now,
            UpdatedAt = now
        }).ExecuteCommandAsync();

        var configSvc = new TransitionConfigService(db, currentUser, currentTenant);
        var iqcToStock = CreateRule("iqc_to_stock", "iqc", "stock_in", pool: "receipt_in");
        iqcToStock.Remaining = new TransitionRemainingFormula { Plus = ["ok"], Minus = ["done"] };
        iqcToStock.Limits =
        [
            new TransitionLimitSpec
            {
                Page = "receipt",
                Detail = "lines",
                Plus = ["qty"],
                Minus = ["in_qty"],
                Via = "origin:receipt"
            }
        ];

        var created = await configSvc.CreateAsync(new TransitionSaveRequest { Config = iqcToStock });
        created.Code.Should().Be("iqc_to_stock");

        var byPage = await configSvc.GetByPageAsync("iqc");
        byPage.Should().ContainSingle(x => x.Code == "iqc_to_stock");

        // 关联链：receipt(500,501) -> iqc(600,601) -> stock_in(801,802)
        await db.Insertable(new LcDocLink
        {
            Id = 7001,
            TenantId = 1,
            FromPage = "receipt",
            FromId = 500,
            FromLineId = 501,
            ToPage = "iqc",
            ToId = 600,
            ToLineId = 601,
            Qty = 80m,
            RuleCode = "receipt_to_iqc",
            Action = "autoPush",
            IsActive = true,
            CreatedBy = 9001,
            CreatedAt = now,
            UpdatedAt = now
        }).ExecuteCommandAsync();

        await db.Insertable(new LcDocLink
        {
            Id = 7002,
            TenantId = 1,
            FromPage = "iqc",
            FromId = 600,
            FromLineId = 601,
            ToPage = "stock_in",
            ToId = 801,
            ToLineId = 802,
            Qty = 15m,
            RuleCode = "iqc_to_stock",
            Action = "pull",
            IsActive = true,
            CreatedBy = 9001,
            CreatedAt = new DateTime(2026, 11, 30, 14, 5, 0, DateTimeKind.Unspecified),
            UpdatedAt = now
        }).ExecuteCommandAsync();

        var qtyEngine = new TransitionQuantityEngine(db, currentTenant);
        var iqcRow = new Dictionary<string, object?> { ["ok_qty"] = 80m, ["in_qty"] = 0m };
        var effective = await qtyEngine.ComputeSourceLineRemainingAsync(
            iqcToStock, "iqc", 600, 601, iqcRow, pages["iqc"].Details[0].Fields);

        // iqc 本身余量 = 80 - 15 = 65；origin:receipt(501) 余量 = 50 - 10 = 40 => 取最小值 40
        effective.SourceCalculation.Remaining.Should().Be(65m);
        effective.LimitValues.Should().ContainSingle().Which.Should().Be(40m);
        effective.EffectiveRemaining.Should().Be(40m);

        var occupiedMsg = await qtyEngine.BuildOccupiedDetailMessageAsync(
            "iqc", 600, 601, rowNo: 1, remaining: effective.EffectiveRemaining, ["iqc_to_stock"]);
        occupiedMsg.Should().Contain("张三");
        occupiedMsg.Should().Contain("RK2611300012");
        occupiedMsg.Should().Contain("15");
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public long? UserId { get; set; }
        public long? TenantId { get; set; }
        public long? OrgId { get; set; }
        public string? Account { get; set; }
        public string? Client => "Web";
        public bool IsSuperAdmin { get; set; }
        public bool IsTenantAdmin { get; set; }
        public bool IsAuthenticated => UserId.HasValue;
        public string? Jti => null;
    }

    private sealed class StubParamSnapshot(IReadOnlyDictionary<string, string> values) : IParamSnapshot
    {
        public T Get<T>(string key, ParamResolveContext? context = null)
        {
            var raw = GetRaw(key, context);
            return (T)Convert.ChangeType(raw, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
        }

        public string GetRaw(string key, ParamResolveContext? context = null)
            => values.TryGetValue(key, out var val)
                ? val
                : throw new KeyNotFoundException($"Param '{key}' not found");

        public Task<T> GetAsync<T>(string key, ParamResolveContext? context = null, CancellationToken ct = default)
            => Task.FromResult(Get<T>(key, context));

        public Task<string> GetRawAsync(string key, ParamResolveContext? context = null, CancellationToken ct = default)
            => Task.FromResult(GetRaw(key, context));
    }
}
