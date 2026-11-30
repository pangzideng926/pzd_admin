using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Rules;
using FluentAssertions;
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
