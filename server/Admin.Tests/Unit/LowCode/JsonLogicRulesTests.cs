using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Datasources;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Users.Entities;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.LowCode;

public sealed class JsonLogicRulesTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class JsonLogicFixtureFile
    {
        public string TodayOverride { get; set; } = "2026-11-30";
        public List<JsonLogicFixtureCase> Cases { get; set; } = [];
    }

    public sealed class JsonLogicFixtureCase
    {
        public string Name { get; set; } = string.Empty;
        public JsonElement Logic { get; set; }
        public JsonElement Data { get; set; }
        public JsonElement Expected { get; set; }
        public string? Today { get; set; }

        public override string ToString() => Name;
    }

    public static IEnumerable<object[]> GetSharedJsonLogicCases()
    {
        var path = ResolveFixturePath();
        var json = File.ReadAllText(path);
        var file = JsonSerializer.Deserialize<JsonLogicFixtureFile>(json, JsonOptions)
            ?? throw new InvalidOperationException($"无法解析规则测试用例文件: {path}");

        file.Cases.Count.Should().BeGreaterThanOrEqualTo(18);
        foreach (var item in file.Cases)
        {
            if (string.IsNullOrWhiteSpace(item.Today))
            {
                item.Today = file.TodayOverride;
            }
            yield return [item];
        }
    }

    private static string ResolveFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "test-fixtures", "lowcode-jsonlogic-cases.json");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("未找到 docs/test-fixtures/lowcode-jsonlogic-cases.json");
    }

    [Theory]
    [MemberData(nameof(GetSharedJsonLogicCases))]
    public void SharedJsonLogicCases_ShouldEvaluateToExpectedResult(JsonLogicFixtureCase testCase)
    {
        var engine = new LowCodeRuleEngine();
        var dataNode = JsonNode.Parse(testCase.Data.GetRawText()) ?? new JsonObject();
        Func<DateOnly>? todayProvider = string.IsNullOrWhiteSpace(testCase.Today)
            ? null
            : () => DateOnly.ParseExact(testCase.Today, "yyyy-MM-dd");

        var actual = engine.Evaluate(testCase.Logic, dataNode, todayProvider);
        var expected = JsonNode.Parse(testCase.Expected.GetRawText());

        AssertJsonNodesEquivalent(actual, expected, testCase.Name);
    }

    [Fact]
    public void DetectCycles_ShouldIdentifySelfLoopMutualCycleCrossScopeCycleAndAllowDag()
    {
        var engine = new LowCodeRuleEngine();

        // 1. 自环：a = a + 1
        var selfLoopRules = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_self",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "a",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"a\"},1]}").RootElement
            }
        };
        engine.DetectCycles(selfLoopRules).Should().NotBeEmpty();

        // 2. 相互循环：a -> b -> a
        var mutualRules = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_ab",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "a",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"b\"},1]}").RootElement
            },
            new()
            {
                Id = "r_ba",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "b",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"a\"},1]}").RootElement
            }
        };
        engine.DetectCycles(mutualRules).Should().NotBeEmpty();

        // 3. 跨单头/单身循环：header.total = sum(items.amount), items.amount = header.total * 0.5
        var crossScopeCycle = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_h",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total",
                Logic = JsonDocument.Parse("{\"sum\":\"items.amount\"}").RootElement
            },
            new()
            {
                Id = "r_d",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "amount",
                Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"header.total\"},0.5]}").RootElement
            }
        };
        engine.DetectCycles(crossScopeCycle).Should().NotBeEmpty();

        // 4. 合法有向无环图：detail.amount -> detail.tax -> header.subtotal -> header.total
        var dagRules = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_total",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"subtotal\"},{\"var\":\"freight\"}]}").RootElement
            },
            new()
            {
                Id = "r_subtotal",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "subtotal",
                Logic = JsonDocument.Parse("{\"sum\":\"items.tax_amount\"}").RootElement
            },
            new()
            {
                Id = "r_tax",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "tax_amount",
                Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"amount\"},1.13]}").RootElement
            },
            new()
            {
                Id = "r_amt",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "amount",
                Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"qty\"},{\"var\":\"price\"}]}").RootElement
            }
        };
        engine.DetectCycles(dagRules).Should().BeEmpty();
    }

    [Fact]
    public void ApplyComputeRules_ShouldRunDetailsBeforeHeaderInTopologicalOrderAndRoundToScale()
    {
        var engine = new LowCodeRuleEngine();
        var config = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "po_calc", Name = "计算测试", Layout = "masterDetail", Audit = "none", OpenMode = "drawer" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "freight", Label = "运费", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" },
                    new FieldConfig { Code = "subtotal", Label = "明细小计", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" },
                    new FieldConfig { Code = "total", Label = "订单总额", DataType = "decimal", Precision = 12, Scale = 2, Control = "money" },
                    new FieldConfig { Code = "line_count", Label = "行数", DataType = "int", Control = "int" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "items",
                    Title = "明细",
                    Fields =
                    [
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int" },
                        new FieldConfig { Code = "price", Label = "单价", DataType = "decimal", Precision = 12, Scale = 4, Control = "decimal" },
                        new FieldConfig { Code = "amount", Label = "未税金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" },
                        new FieldConfig { Code = "tax_amount", Label = "含税金额", DataType = "decimal", Precision = 12, Scale = 3, Control = "decimal" }
                    ]
                }
            ],
            // 故意反序定义规则，验证拓扑排序：detail.amount -> detail.tax_amount -> header.subtotal -> header.total
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_total",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "total",
                    Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"subtotal\"},{\"var\":\"freight\"}]}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_count",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "line_count",
                    Logic = JsonDocument.Parse("{\"count\":\"items\"}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_subtotal",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "subtotal",
                    Logic = JsonDocument.Parse("{\"sum\":\"details.items.tax_amount\"}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_tax",
                    Type = "compute",
                    Scope = RuleScope.ForDetail("items"),
                    Target = "tax_amount",
                    Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"amount\"},1.135]}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_amount",
                    Type = "compute",
                    Scope = RuleScope.ForDetail("items"),
                    Target = "amount",
                    Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"qty\"},{\"var\":\"price\"}]}").RootElement
                }
            ]
        };

        var headerValues = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["freight"] = 10.00m
        };
        var details = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal)
        {
            ["items"] =
            [
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["qty"] = 3, ["price"] = 1.005m },
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["qty"] = 2, ["price"] = 5.000m }
            ]
        };

        engine.ApplyComputeRules(config, headerValues, details);

        // row 0: 3 * 1.005 = 3.015 -> scale(2) AwayFromZero = 3.02; 3.02 * 1.135 = 3.4277 -> scale(3) = 3.428
        details["items"][0]["amount"].Should().Be(3.02m);
        details["items"][0]["tax_amount"].Should().Be(3.428m);

        // row 1: 2 * 5 = 10.00; 10.00 * 1.135 = 11.35
        details["items"][1]["amount"].Should().Be(10.00m);
        details["items"][1]["tax_amount"].Should().Be(11.35m);

        // header subtotal = 3.428 + 11.35 = 14.778 -> scale(2) = 14.78
        headerValues["subtotal"].Should().Be(14.78m);
        // header total = 14.78 + 10.00 = 24.78
        headerValues["total"].Should().Be(24.78m);
        headerValues["line_count"].Should().Be(2);
    }

    [Fact]
    public void PageConfigValidator_ShouldValidateSumCountRefsAndRejectCircularComputeRules()
    {
        // 1. 合法 sum/count（含平铺与 details 前缀）应通过
        var validCfg = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "sum_count_ok", Name = "汇总校验", Layout = "masterDetail", Audit = "none", OpenMode = "tab" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "total_amt", Label = "总金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" },
                    new FieldConfig { Code = "row_cnt", Label = "行数", DataType = "int", Control = "int" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "明细",
                    Fields = [new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }]
                }
            ],
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r1",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "total_amt",
                    Logic = JsonDocument.Parse("{\"sum\":\"lines.amount\"}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r2",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "row_cnt",
                    Logic = JsonDocument.Parse("{\"count\":\"details.lines\"}").RootElement
                }
            ]
        };
        PageConfigValidator.Validate(validCfg).Should().BeEmpty();

        // 2. sum 引用不存在的明细字段应报错 UNKNOWN_FIELD_REF
        var badSumCfg = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "sum_bad_ref", Name = "错误引用", Layout = "masterDetail", Audit = "none", OpenMode = "tab" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields = [new FieldConfig { Code = "total_amt", Label = "总金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "明细",
                    Fields = [new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }]
                }
            ],
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_bad_sum",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "total_amt",
                    Logic = JsonDocument.Parse("{\"sum\":\"lines.nonexistent\"}").RootElement
                }
            ]
        };
        PageConfigValidator.Validate(badSumCfg).Should().Contain(e => e.Code == "UNKNOWN_FIELD_REF");

        // 3. 循环依赖应返回 CIRCULAR_RULE_DEPENDENCY
        var cyclicCfg = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "cyclic_rules", Name = "循环依赖", Layout = "single", Audit = "none", OpenMode = "tab" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "a", Label = "字段A", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" },
                    new FieldConfig { Code = "b", Label = "字段B", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }
                ]
            },
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_a",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "a",
                    Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"b\"},1]}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_b",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "b",
                    Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"a\"},1]}").RootElement
                }
            ]
        };
        PageConfigValidator.Validate(cyclicCfg).Should().Contain(e => e.Code == "CIRCULAR_RULE_DEPENDENCY" && e.Path == "rules");
    }

    [Fact]
    public void DetectCycles_ShouldResolveHeadAndLinePrefixesAndIgnoreExternalContextRefs()
    {
        var engine = new LowCodeRuleEngine();

        // 1. head.* 相互循环：header.a -> head.b -> header.a
        var headCycle = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_a",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "a",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"head.b\"},1]}").RootElement
            },
            new()
            {
                Id = "r_b",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "b",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"head.a\"},1]}").RootElement
            }
        };
        engine.DetectCycles(headCycle).Should().NotBeEmpty();

        // 2. line.* 明细内循环：details.items.x -> line.y -> line.x
        var lineCycle = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_x",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "x",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"line.y\"},1]}").RootElement
            },
            new()
            {
                Id = "r_y",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "y",
                Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"line.x\"},1]}").RootElement
            }
        };
        engine.DetectCycles(lineCycle).Should().NotBeEmpty();

        // 3. 跨作用域循环（head.* + sum）：header.total = sum(items.amount), items.amount = head.total * 0.5
        var crossHeadCycle = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_h",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total",
                Logic = JsonDocument.Parse("{\"sum\":\"items.amount\"}").RootElement
            },
            new()
            {
                Id = "r_d",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "amount",
                Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"head.total\"},0.5]}").RootElement
            }
        };
        engine.DetectCycles(crossHeadCycle).Should().NotBeEmpty();

        // 4. 合法 DAG 使用 head.* / line.* / ref.* / param.* / user.* / today 应无环
        var validDag = new List<PageRuleConfig>
        {
            new()
            {
                Id = "r_line_amt",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "amount",
                Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"line.qty\"},{\"var\":\"ref.material_id.price\"}]}").RootElement
            },
            new()
            {
                Id = "r_head_total",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total",
                Logic = JsonDocument.Parse("{\"*\":[{\"sum\":\"items.amount\"},{\"+\":[1,{\"var\":\"param.po.tax_rate\"}]}]}").RootElement
            }
        };
        engine.DetectCycles(validDag).Should().BeEmpty();
    }

    [Fact]
    public void ApplyComputeRules_WithRuleEvalContext_ShouldExposeHeadHeaderLineRefParamUserToday()
    {
        var engine = new LowCodeRuleEngine();
        var config = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "po_ctx", Name = "上下文计算", Layout = "masterDetail" },
            Header = new PageHeaderConfig
            {
                Fields =
                [
                    new FieldConfig { Code = "discount_rate", Label = "折扣率", DataType = "decimal", Precision = 6, Scale = 4, Control = "decimal" },
                    new FieldConfig { Code = "total", Label = "含税总额", DataType = "decimal", Precision = 12, Scale = 2, Control = "money" },
                    new FieldConfig { Code = "eval_date", Label = "计算日期", DataType = "string", Control = "input" },
                    new FieldConfig { Code = "header_line_probe", Label = "单头无line探针", DataType = "string", Control = "input" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "明细",
                    Fields =
                    [
                        new FieldConfig { Code = "material_id", Label = "物料", DataType = "string", Control = "lookup" },
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" },
                        new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }
                    ]
                }
            ],
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_line_amt",
                    Type = "compute",
                    Scope = RuleScope.ForDetail("lines"),
                    Target = "amount",
                    Logic = JsonDocument.Parse(
                        "{\"*\":[{\"var\":\"line.qty\"},{\"var\":\"ref.material_id.std_price\"},{\"-\":[1,{\"var\":\"head.discount_rate\"}]}]}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_head_total",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "total",
                    Logic = JsonDocument.Parse(
                        "{\"+\":[{\"sum\":\"details.lines.amount\"},{\"*\":[{\"var\":\"header.discount_rate\"},{\"var\":\"param.po.base_fee\"}]}]}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_eval_date",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "eval_date",
                    Logic = JsonDocument.Parse("{\"var\":\"today\"}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r_no_line_in_header",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "header_line_probe",
                    Logic = JsonDocument.Parse("{\"if\":[{\"==\":[{\"var\":\"line.qty\"},null]},\"NO_LINE\",\"HAS_LINE\"]}").RootElement
                }
            ]
        };

        var headerValues = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["discount_rate"] = 0.10m
        };
        var details = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal)
        {
            ["lines"] =
            [
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["material_id"] = "M1", ["qty"] = 3m }
            ]
        };

        var evalCtx = new RuleEvalContext
        {
            Header = headerValues,
            Details = details,
            RefData = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal)
            {
                ["material_id"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["std_price"] = 20.00m
                }
            },
            ParamValues = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["po.base_fee"] = 50.00m
            },
            User = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "99",
                ["roles"] = new[] { "buyer" }
            },
            Today = new DateOnly(2026, 11, 30)
        };

        engine.ApplyComputeRules(config, evalCtx, headerValues, details);

        // line: 3 * 20 * (1 - 0.10) = 54.00
        details["lines"][0]["amount"].Should().Be(54.00m);
        // header: 54.00 + (0.10 * 50.00) = 59.00
        headerValues["total"].Should().Be(59.00m);
        headerValues["eval_date"].Should().Be("2026-11-30");
        headerValues["header_line_probe"].Should().Be("NO_LINE");
    }

    [Fact]
    public void EvaluateValidateIssues_ShouldFilterByStagesAndReturnLevelAndField()
    {
        var engine = new LowCodeRuleEngine();
        var config = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "po_val", Name = "阶段校验", Layout = "masterDetail" },
            Header = new PageHeaderConfig
            {
                Fields =
                [
                    new FieldConfig { Code = "delivery_date", Label = "交货日期", DataType = "date", Control = "date" },
                    new FieldConfig { Code = "remark", Label = "备注", DataType = "string", Control = "input" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "明细",
                    Fields =
                    [
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "decimal", Control = "decimal" },
                        new FieldConfig { Code = "lot_no", Label = "批号", DataType = "string", Control = "input" }
                    ]
                }
            ],
            Rules =
            [
                // stages 为空默认仅在 save 生效，level 默认 error，field 优先于 target
                new PageRuleConfig
                {
                    Id = "r_save_warn_date",
                    Type = "validate",
                    Scope = RuleScope.ForHeader(),
                    Target = "remark",
                    Field = "delivery_date",
                    Level = "warn",
                    Stages = null,
                    Message = "交货日期早于今日，确认继续？",
                    Logic = JsonDocument.Parse("{\">=\":[{\"var\":\"head.delivery_date\"},{\"var\":\"today\"}]}").RootElement
                },
                // 仅在 audit / confirm 阶段生效
                new PageRuleConfig
                {
                    Id = "r_audit_lot",
                    Type = "validate",
                    Scope = RuleScope.ForDetail("lines"),
                    Target = "lot_no",
                    Field = null,
                    Level = "error",
                    Stages = ["confirm", "audit"],
                    Message = "审核前必须填写批号",
                    Logic = JsonDocument.Parse("{\"!=\":[{\"var\":\"line.lot_no\"},\"\"]}").RootElement
                }
            ]
        };

        var context = new RuleEvalContext
        {
            Header = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["delivery_date"] = "2026-11-20"
            },
            Details = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal)
            {
                ["lines"] =
                [
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["qty"] = 5m, ["lot_no"] = "" }
                ]
            },
            Today = new DateOnly(2026, 11, 30)
        };

        var saveIssues = engine.EvaluateValidateIssues(config, context, stage: "save");
        saveIssues.Should().ContainSingle();
        saveIssues[0].RuleId.Should().Be("r_save_warn_date");
        saveIssues[0].Level.Should().Be("warn");
        saveIssues[0].Field.Should().Be("delivery_date");
        saveIssues[0].Target.Should().Be("remark");
        saveIssues[0].ScopeKind.Should().Be("header");

        var auditIssues = engine.EvaluateValidateIssues(config, context, stage: "audit");
        auditIssues.Should().ContainSingle();
        auditIssues[0].RuleId.Should().Be("r_audit_lot");
        auditIssues[0].Level.Should().Be("error");
        auditIssues[0].Field.Should().Be("lot_no");
        auditIssues[0].ScopeKind.Should().Be("detail");
        auditIssues[0].DetailCode.Should().Be("lines");
        auditIssues[0].RowIndex.Should().Be(0);
    }

    [Fact]
    public async Task EvaluateRequireLinkedIssuesAsync_ShouldCheckStageConditionIdsAndCallback()
    {
        var engine = new LowCodeRuleEngine();
        var config = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "in_stock", Name = "入库单", Layout = "masterDetail" },
            Rules =
            [
                // 1. 单头规则：logic 为空视作恒成立，stages = ["audit"]
                new PageRuleConfig
                {
                    Id = "r_head_link",
                    Type = "requireLinked",
                    Scope = RuleScope.ForHeader(),
                    Field = "po_no",
                    Level = "error",
                    Stages = ["audit"],
                    Linked = new RequireLinkedConfig { Page = "po_order", Status = "audited", Direction = "up" },
                    Message = "入库单审核前必须关联已审核采购订单"
                },
                // 2. 明细规则：当 ref.material_id.inspect_mode == "strict" 时要求关联已审核检验单，stages 默认 save + audit
                new PageRuleConfig
                {
                    Id = "r_line_iqc",
                    Type = "requireLinked",
                    Scope = RuleScope.ForDetail("lines"),
                    Field = "material_id",
                    Level = "warn",
                    Stages = ["save", "audit"],
                    Linked = new RequireLinkedConfig { Page = "iqc_order", Status = "audited", Direction = "up" },
                    Logic = JsonDocument.Parse("{\"==\":[{\"var\":\"ref.material_id.inspect_mode\"},\"strict\"]}").RootElement,
                    Message = "严控物料行必须关联已审核检验单"
                }
            ]
        };

        // Case A: 无 id 时视为暂无关联（即使回调返回 true 也不应认为已关联）
        var unsavedCtx = new RuleEvalContext
        {
            Header = new Dictionary<string, object?>(StringComparer.Ordinal),
            Details = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal)
            {
                ["lines"] = [new Dictionary<string, object?>(StringComparer.Ordinal) { ["qty"] = 10m }]
            },
            RefData = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal)
            {
                ["material_id"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["inspect_mode"] = "strict" }
            }
        };

        var callbackCount = 0;
        var unsavedIssues = await engine.EvaluateRequireLinkedIssuesAsync(
            config,
            unsavedCtx,
            stage: "audit",
            (req, _) =>
            {
                callbackCount++;
                return Task.FromResult(true);
            });

        callbackCount.Should().Be(0);
        unsavedIssues.Should().HaveCount(2);
        unsavedIssues.Should().Contain(i => i.RuleId == "r_head_link" && i.Level == "error" && i.ScopeKind == "header");
        unsavedIssues.Should().Contain(i => i.RuleId == "r_line_iqc" && i.Level == "warn" && i.ScopeKind == "detail" && i.DetailCode == "lines" && i.RowIndex == 0);

        // Case B: 有 id 时调用回调，仅行 202 返回 false，单头返回 true
        var savedCtx = new RuleEvalContext
        {
            Header = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "101" },
            Details = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal)
            {
                ["lines"] =
                [
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = 201L },
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "202" }
                ]
            },
            RefData = unsavedCtx.RefData
        };

        var requests = new List<RuleLinkedCheckRequest>();
        var savedIssues = await engine.EvaluateRequireLinkedIssuesAsync(
            config,
            savedCtx,
            stage: "audit",
            (req, _) =>
            {
                requests.Add(req);
                return Task.FromResult(req.LineId != 202L);
            });

        requests.Should().HaveCount(3);
        requests.Should().Contain(r => r.RuleId == "r_head_link" && r.RecordId == 101L && r.LineId == null && r.PageCode == "in_stock");
        requests.Should().Contain(r => r.RuleId == "r_line_iqc" && r.RecordId == 101L && r.LineId == 202L && r.DetailCode == "lines");
        savedIssues.Should().ContainSingle(i => i.RuleId == "r_line_iqc" && i.RowIndex == 1 && i.Level == "warn" && i.Field == "material_id");

        // Case C: 条件不成立时不触发 requireLinked
        var nonStrictCtx = new RuleEvalContext
        {
            Header = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = 101L },
            Details = savedCtx.Details,
            RefData = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal)
            {
                ["material_id"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["inspect_mode"] = "loose" }
            }
        };

        var saveStageIssues = await engine.EvaluateRequireLinkedIssuesAsync(
            config,
            nonStrictCtx,
            stage: "save",
            (_, _) => Task.FromResult(false));
        saveStageIssues.Should().BeEmpty();
    }

    [Fact]
    public async Task RuleReferenceLoader_ShouldLoadPageEntitySqlDeclaredFieldsOnlyAndEnforceTenantIsolation()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_ref_loader_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";

        try
        {
            using var db = CreateSqliteClient(connStr);
            db.CodeFirst.InitTables(
                typeof(LcPage),
                typeof(LcPageVersion),
                typeof(LcDatasource),
                typeof(SysUser),
                typeof(SysOrg),
                typeof(SysPost),
                typeof(SysDemoOrder),
                typeof(SysDemoOrderLine));

            var now = DateTime.UtcNow;

            // 1. 准备被引用页面 md_material（含物理表上的未声明隐藏列 secret_cost）
            var materialPageCfg = new PageConfig
            {
                Basic = new PageBasicConfig { Code = "md_material", Name = "物料主数据", Layout = "single", Audit = "confirmAudit" },
                Header = new PageHeaderConfig
                {
                    Fields =
                    [
                        new FieldConfig { Code = "code", Label = "编码", DataType = "string", Control = "input" },
                        new FieldConfig { Code = "inspect_mode", Label = "检验方式", DataType = "string", Control = "input" }
                    ]
                }
            };
            var materialCfgJson = JsonSerializer.Serialize(materialPageCfg, JsonOptions);

            await db.Insertable(new LcPage
            {
                Id = 3001,
                TenantId = 1,
                Code = "md_material",
                Name = "物料主数据",
                Status = LcPageStatus.Published,
                DraftJson = materialCfgJson,
                PublishedVersion = 1,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            await db.Insertable(new LcPageVersion
            {
                Id = 3002,
                TenantId = 1,
                PageId = 3001,
                Version = 1,
                ConfigJson = materialCfgJson,
                DdlJson = "[]",
                PublishedBy = 1,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            await db.Ado.ExecuteCommandAsync(
                """
                CREATE TABLE "lc_md_material" (
                    "id" INTEGER PRIMARY KEY,
                    "tenant_id" INTEGER NOT NULL,
                    "is_deleted" INTEGER NOT NULL DEFAULT 0,
                    "doc_status" INTEGER NOT NULL DEFAULT 0,
                    "code" TEXT NOT NULL,
                    "inspect_mode" TEXT NOT NULL,
                    "secret_cost" REAL NOT NULL
                );
                INSERT INTO "lc_md_material" ("id", "tenant_id", "is_deleted", "doc_status", "code", "inspect_mode", "secret_cost")
                VALUES (501, 1, 0, 2, 'MAT-01', 'strict', 999.99),
                       (502, 2, 0, 2, 'MAT-T2', 'loose', 888.88);
                """);

            // 2. 准备系统绑定页面 demo_order
            var demoOrderCfg = new PageConfig
            {
                Basic = new PageBasicConfig { Code = "demo_order", Name = "示例订单", Storage = "system", SystemSource = "demo_order", Audit = "confirmAudit" },
                Header = new PageHeaderConfig
                {
                    Fields =
                    [
                        new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Control = "serial" },
                        new FieldConfig { Code = "customer_name", Label = "客户", DataType = "string", Control = "input" }
                    ]
                }
            };
            var demoOrderCfgJson = JsonSerializer.Serialize(demoOrderCfg, JsonOptions);
            await db.Insertable(new LcPage
            {
                Id = 3011,
                TenantId = 1,
                Code = "demo_order",
                Name = "示例订单",
                Status = LcPageStatus.Published,
                DraftJson = demoOrderCfgJson,
                PublishedVersion = 1,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
            await db.Insertable(new LcPageVersion
            {
                Id = 3012,
                TenantId = 1,
                PageId = 3011,
                Version = 1,
                ConfigJson = demoOrderCfgJson,
                DdlJson = "[]",
                PublishedBy = 1,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
            await db.Insertable(new SysDemoOrder
            {
                Id = 601,
                TenantId = 1,
                OrderNo = "DO-001",
                CustomerName = "宏远客户",
                Remark = "内部备注不应泄露",
                DocStatus = 2,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            // 3. 准备 entity 数据（user / org / post）
            await db.Insertable(new SysOrg
            {
                Id = 701,
                TenantId = 1,
                ParentId = 0,
                Name = "质检部",
                Code = "QC",
                Type = 2,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            await db.Insertable(new SysUser
            {
                Id = 801,
                TenantId = 1,
                Account = "inspector1",
                PasswordHash = "SECRET_HASH_MUST_NOT_LEAK",
                Name = "李质检",
                OrgId = 701,
                Phone = "13800138000",
                Status = 1,
                IsSuperAdmin = true,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            await db.Insertable(new SysPost
            {
                Id = 901,
                TenantId = 1,
                Name = "高级检验员",
                Code = "SENIOR_QC",
                Status = 1,
                Remark = "未声明备注",
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            // 4. 准备 SQL 数据源与模拟执行器（模拟返回含未声明列 secret_col 的 Raw）
            await db.Insertable(new LcDatasource
            {
                Id = 4001,
                Code = "supplier_sql",
                Name = "供应商SQL",
                SqlText = "SELECT id, name, secret_col FROM sup WHERE tenant_id = @tenant_id",
                ParamsJson = "[]",
                ValueField = "id",
                LabelField = "name",
                MaxRows = 50,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            var fakeSqlExecutor = new StubSqlDatasourceExecutor(new SqlDatasourceTestResult
            {
                Total = 1,
                Columns = ["id", "name", "secret_col"],
                Items =
                [
                    new RuntimeOptionItem
                    {
                        Value = "55",
                        Label = "华东供应商",
                        Raw = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["id"] = "55",
                            ["name"] = "华东供应商",
                            ["secret_col"] = "LEAK_FORBIDDEN"
                        }
                    }
                ]
            });

            var systemRegistry = new SystemPageSourceRegistry([new DemoOrderSystemPageSource()], []);
            var loader = new RuleReferenceLoader(fakeSqlExecutor, systemRegistry);

            // 5. 配置主页面（单头引用 user/org/post/sql/demo_order，明细引用 md_material）
            var mainConfig = new PageConfig
            {
                Basic = new PageBasicConfig { Code = "in_stock", Name = "入库单", Layout = "masterDetail" },
                Header = new PageHeaderConfig
                {
                    Fields =
                    [
                        new FieldConfig
                        {
                            Code = "inspector_id",
                            Label = "检验员",
                            DataType = "string",
                            Control = "lookup",
                            Source = new DataSourceRef { Type = "entity", Entity = "user" }
                        },
                        new FieldConfig
                        {
                            Code = "dept_id",
                            Label = "部门",
                            DataType = "string",
                            Control = "lookup",
                            Source = new DataSourceRef { Type = "entity", Entity = "org" }
                        },
                        new FieldConfig
                        {
                            Code = "post_id",
                            Label = "岗位",
                            DataType = "string",
                            Control = "lookup",
                            Source = new DataSourceRef { Type = "entity", Entity = "post" }
                        },
                        new FieldConfig
                        {
                            Code = "supplier_id",
                            Label = "供应商",
                            DataType = "string",
                            Control = "lookup",
                            Source = new DataSourceRef { Type = "sql", DatasourceCode = "supplier_sql" }
                        },
                        new FieldConfig
                        {
                            Code = "source_order_id",
                            Label = "来源订单",
                            DataType = "string",
                            Control = "lookup",
                            Source = new DataSourceRef { Type = "page", PageCode = "demo_order", ValueField = "id", LabelField = "order_no" }
                        },
                        new FieldConfig
                        {
                            Code = "unused_lookup",
                            Label = "未被规则引用字段",
                            DataType = "string",
                            Control = "lookup",
                            Source = new DataSourceRef { Type = "entity", Entity = "user" }
                        }
                    ]
                },
                Details =
                [
                    new DetailTableConfig
                    {
                        Code = "lines",
                        Title = "明细",
                        Fields =
                        [
                            new FieldConfig
                            {
                                Code = "material_id",
                                Label = "物料",
                                DataType = "string",
                                Control = "lookup",
                                Source = new DataSourceRef { Type = "page", PageCode = "md_material", ValueField = "id", LabelField = "code" }
                            }
                        ]
                    }
                ],
                Rules =
                [
                    new PageRuleConfig
                    {
                        Id = "r_ref_check",
                        Type = "validate",
                        Scope = RuleScope.ForDetail("lines"),
                        Logic = JsonDocument.Parse(
                            """
                            {
                              "and": [
                                { "==": [{ "var": "ref.material_id.inspect_mode" }, "strict"] },
                                { "==": [{ "var": "ref.inspector_id.account" }, "inspector1"] },
                                { "==": [{ "var": "ref.dept_id.code" }, "QC"] },
                                { "==": [{ "var": "ref.post_id.code" }, "SENIOR_QC"] },
                                { "==": [{ "var": "ref.supplier_id.name" }, "华东供应商"] },
                                { "==": [{ "var": "ref.source_order_id.customer_name" }, "宏远客户"] },
                                { "==": [{ "var": "param.qc.strict_mode" }, true] }
                              ]
                            }
                            """).RootElement
                    }
                ]
            };

            loader.ExtractReferencedFields(mainConfig).Should().BeEquivalentTo(
                ["material_id", "inspector_id", "dept_id", "post_id", "supplier_id", "source_order_id"]);
            loader.ExtractReferencedParamKeys(mainConfig).Should().BeEquivalentTo(["qc.strict_mode"]);

            var headerValues = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["inspector_id"] = "801",
                ["dept_id"] = "701",
                ["post_id"] = "901",
                ["supplier_id"] = "55",
                ["source_order_id"] = "601",
                ["unused_lookup"] = "801"
            };
            var details = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal)
            {
                ["lines"] =
                [
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["material_id"] = "501" },
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["material_id"] = "502" } // 属于 tenant 2，严禁加载！
                ]
            };

            // 行 0（租户 1 物料）
            var refDataRow0 = await loader.LoadRefDataAsync(db, mainConfig, tenantId: 1, headerValues, details, rowIndex: 0, detailCode: "lines");
            refDataRow0.Should().NotContainKey("unused_lookup");

            refDataRow0["material_id"]["code"].Should().Be("MAT-01");
            refDataRow0["material_id"]["inspect_mode"].Should().Be("strict");
            refDataRow0["material_id"].Should().NotContainKey("secret_cost");
            refDataRow0["material_id"].Should().NotContainKey("tenant_id");

            refDataRow0["source_order_id"]["order_no"].Should().Be("DO-001");
            refDataRow0["source_order_id"]["customer_name"].Should().Be("宏远客户");
            refDataRow0["source_order_id"].Should().NotContainKey("remark");

            refDataRow0["inspector_id"]["account"].Should().Be("inspector1");
            refDataRow0["inspector_id"].Should().NotContainKey("passwordHash");
            refDataRow0["inspector_id"].Should().NotContainKey("PasswordHash");
            refDataRow0["inspector_id"].Should().NotContainKey("isSuperAdmin");

            refDataRow0["dept_id"]["code"].Should().Be("QC");
            refDataRow0["post_id"]["code"].Should().Be("SENIOR_QC");
            refDataRow0["post_id"].Should().NotContainKey("remark");

            refDataRow0["supplier_id"]["name"].Should().Be("华东供应商");
            refDataRow0["supplier_id"].Should().NotContainKey("secret_col");

            // 行 1 引用租户 2 的物料 502：租户隔离不得返回
            var refDataRow1 = await loader.LoadRefDataAsync(db, mainConfig, tenantId: 1, headerValues, details, rowIndex: 1, detailCode: "lines");
            refDataRow1.Should().NotContainKey("material_id");
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    [Fact]
    public async Task RuleReferenceLoader_ResolveParamValuesAsync_ShouldResolveSnapshotWithDimensions()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wp3_param_loader_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath}";

        try
        {
            using var db = CreateSqliteClient(connStr);
            db.CodeFirst.InitTables(typeof(SysParamDef), typeof(SysParamValue));

            var now = DateTime.UtcNow;
            await db.Insertable(new List<SysParamDef>
            {
                new()
                {
                    Id = 1,
                    Key = "qc.strict_mode",
                    Name = "严控检验",
                    Module = "质检",
                    ValueType = ParamValueTypes.Bool,
                    DefaultValue = "false",
                    ScopesJson = "[\"material\",\"global\"]",
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new()
                {
                    Id = 2,
                    Key = "po.max_discount",
                    Name = "最大折扣",
                    Module = "采购",
                    ValueType = ParamValueTypes.Decimal,
                    DefaultValue = "0.10",
                    ScopesJson = "[\"partner\",\"global\"]",
                    CreatedAt = now,
                    UpdatedAt = now
                }
            }).ExecuteCommandAsync();

            await db.Insertable(new List<SysParamValue>
            {
                new()
                {
                    Id = 11,
                    TenantId = 1,
                    Key = "qc.strict_mode",
                    ScopeType = ParamScopeTypes.Material,
                    ScopeId = 501,
                    Value = "true",
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new()
                {
                    Id = 12,
                    TenantId = 1,
                    Key = "po.max_discount",
                    ScopeType = ParamScopeTypes.Global,
                    ScopeId = 0,
                    Value = "0.25",
                    CreatedAt = now,
                    UpdatedAt = now
                }
            }).ExecuteCommandAsync();

            var tenantCtx = new TenantContext();
            using var _ = tenantCtx.Change(1);
            using var memCache = new MemoryCache(new MemoryCacheOptions());
            var resolver = new ParamResolver(db, tenantCtx, memCache);
            var snapshot = await resolver.CreateSnapshotAsync();

            var config = new PageConfig
            {
                Basic = new PageBasicConfig { Code = "po_order", Name = "采购单" },
                Header = new PageHeaderConfig
                {
                    Fields =
                    [
                        new FieldConfig
                        {
                            Code = "discount",
                            Label = "折扣",
                            DataType = "decimal",
                            Control = "decimal",
                            Form = new FieldFormConfig
                            {
                                ReadonlyWhen = JsonDocument.Parse("{\"==\":[{\"var\":\"param.qc.strict_mode\"},true]}").RootElement
                            }
                        }
                    ]
                },
                Rules =
                [
                    new PageRuleConfig
                    {
                        Id = "r_discount",
                        Type = "validate",
                        Scope = RuleScope.ForHeader(),
                        Field = "discount",
                        Logic = JsonDocument.Parse("{\"<=\":[{\"var\":\"head.discount\"},{\"var\":\"param.po.max_discount\"}]}").RootElement
                    }
                ]
            };

            var loader = new RuleReferenceLoader();
            var paramValues = await loader.ResolveParamValuesAsync(
                snapshot,
                config,
                new ParamResolveContext(MaterialId: 501));

            paramValues["qc.strict_mode"].Should().Be(true);
            paramValues["po.max_discount"].Should().Be(0.25m);

            // 联动规则引擎验证
            var engine = new LowCodeRuleEngine();
            var evalCtx = new RuleEvalContext
            {
                Header = new Dictionary<string, object?>(StringComparer.Ordinal) { ["discount"] = 0.30m },
                ParamValues = paramValues
            };
            var issues = engine.EvaluateValidateIssues(config, evalCtx, stage: "save");
            issues.Should().ContainSingle(i => i.RuleId == "r_discount" && i.Field == "discount");
        }
        finally
        {
            TryDeleteSqliteFiles(dbPath);
        }
    }

    private sealed class StubSqlDatasourceExecutor(SqlDatasourceTestResult result) : ISqlDatasourceExecutor
    {
        public Task<SqlDatasourceTestResult> ExecuteAsync(
            LcDatasource datasource,
            IReadOnlyDictionary<string, object?> customParams,
            string? keyword,
            int page,
            int pageSize,
            IReadOnlyCollection<string>? valueFilters = null,
            CancellationToken ct = default)
            => Task.FromResult(result);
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
                continue;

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

    private static void AssertJsonNodesEquivalent(JsonNode? actual, JsonNode? expected, string caseName)
    {
        if (expected is null)
        {
            actual.Should().BeNull($"用例 '{caseName}' 期望结果为 null");
            return;
        }

        actual.Should().NotBeNull($"用例 '{caseName}' 期望结果为 {expected.ToJsonString()}");

        if (expected is JsonValue expVal && actual is JsonValue actVal)
        {
            if (expVal.TryGetValue<decimal>(out var expDec) && actVal.TryGetValue<decimal>(out var actDec))
            {
                actDec.Should().Be(expDec, $"用例 '{caseName}' 数值结果不匹配");
                return;
            }

            if (expVal.TryGetValue<bool>(out var expBool) && actVal.TryGetValue<bool>(out var actBool))
            {
                actBool.Should().Be(expBool, $"用例 '{caseName}' 布尔结果不匹配");
                return;
            }

            if (expVal.TryGetValue<string>(out var expStr) && actVal.TryGetValue<string>(out var actStr))
            {
                actStr.Should().Be(expStr, $"用例 '{caseName}' 字符串结果不匹配");
                return;
            }
        }

        actual!.ToJsonString().Should().Be(expected.ToJsonString(), $"用例 '{caseName}' JSON 结果不匹配");
    }
}
