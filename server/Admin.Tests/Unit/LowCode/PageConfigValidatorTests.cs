using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using FluentAssertions;
using Xunit;

namespace Admin.Tests.Unit.LowCode;

public sealed class PageConfigValidatorTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class FixtureCaseFile
    {
        public List<FixtureCase> Cases { get; set; } = [];
    }

    public sealed class FixtureCase
    {
        public string Name { get; set; } = string.Empty;
        public JsonElement Config { get; set; }
        public bool ExpectedValid { get; set; }
        public List<string> ExpectedErrorCodes { get; set; } = [];

        public override string ToString() => Name;
    }

    public static IEnumerable<object[]> GetSharedValidateCases()
    {
        var path = ResolveFixturePath();
        var json = File.ReadAllText(path);
        var file = JsonSerializer.Deserialize<FixtureCaseFile>(json, JsonOptions)
            ?? throw new InvalidOperationException($"无法解析共享测试用例文件: {path}");

        foreach (var item in file.Cases)
        {
            yield return [item];
        }
    }

    private static string ResolveFixturePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "test-fixtures", "lowcode-validate-cases.json");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("未找到 docs/test-fixtures/lowcode-validate-cases.json");
    }

    [Theory]
    [MemberData(nameof(GetSharedValidateCases))]
    public void SharedValidateCases_ShouldMatchExpectedOutcome(FixtureCase testCase)
    {
        var configJson = testCase.Config.GetRawText();
        var errors = PageConfigValidator.ValidateJson(configJson, out _);

        if (testCase.ExpectedValid)
        {
            errors.Should().BeEmpty($"用例 '{testCase.Name}' 期望校验通过，实际错误: {string.Join("; ", errors.Select(e => $"{e.Code}:{e.Message}"))}");
        }
        else
        {
            errors.Should().NotBeEmpty($"用例 '{testCase.Name}' 期望校验失败");
            var actualCodes = errors.Select(e => e.Code).ToHashSet(StringComparer.Ordinal);
            foreach (var expectedCode in testCase.ExpectedErrorCodes)
            {
                actualCodes.Should().Contain(expectedCode, $"用例 '{testCase.Name}' 应包含错误码 {expectedCode}");
            }
        }
    }

    [Fact]
    public void Validate_ShouldRejectAllReservedColumnNames()
    {
        string[] reserved =
        [
            "id", "tenant_id", "org_id", "created_by", "created_at",
            "updated_by", "updated_at", "is_deleted", "version", "row_version",
            "doc_status", "confirmed_by", "confirmed_at", "audited_by", "audited_at",
            "closed_by", "closed_at", "progress", "no_source",
            "header_id", "sort"
        ];

        var fields = reserved
            .Select(code => new FieldConfig
            {
                Code = code,
                Label = $"保留字_{code}",
                DataType = "string",
                Length = 50,
                Control = "input"
            })
            .ToList();

        var config = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "reserved_all", Name = "保留字全量测试", Layout = "single", Audit = "none", OpenMode = "tab" },
            Header = new PageHeaderConfig { Columns = 2, Fields = fields }
        };

        var errors = PageConfigValidator.Validate(config);
        errors.Count(e => e.Code == "RESERVED_COLUMN").Should().Be(reserved.Length);
    }

    [Fact]
    public void CompileMeta_ShouldBuildPhysicalNamesDictCodeDefaultAndAuditFlag()
    {
        var config = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "purchase_order",
                Name = "采购订单",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer",
                Drawer = new DrawerConfig { Placement = "right", Size = 70 }
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig
                    {
                        Code = "order_no",
                        Label = "订单号",
                        DataType = "string",
                        Length = 64,
                        Control = "serial",
                        Required = true,
                        Unique = true,
                        Default = new FieldDefaultConfig { Type = "serial", Value = JsonDocument.Parse("\"CG{yyMMdd}{seq:4}\"").RootElement }
                    },
                    new FieldConfig
                    {
                        Code = "po_type",
                        Label = "采购类型",
                        DataType = "string",
                        Length = 32,
                        Control = "select",
                        Source = new DataSourceRef { Type = "dict", DictCode = "po_type_dict" },
                        Default = new FieldDefaultConfig { Type = "const", Value = JsonDocument.Parse("\"normal\"").RootElement }
                    }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "items",
                    Title = "采购明细",
                    AllowAdd = true,
                    AllowDelete = true,
                    Fields =
                    [
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true }
                    ]
                }
            ]
        };

        var meta = PageConfigValidator.ValidateAndCompile(config);

        meta.PageCode.Should().Be("purchase_order");
        meta.HasAuditColumns.Should().BeTrue();
        meta.HeaderTable.Role.Should().Be(LcTableRole.Header);
        meta.HeaderTable.Code.Should().Be("header");
        meta.HeaderTable.PhysicalName.Should().Be("lc_purchase_order");
        meta.HeaderTable.HasAuditColumns.Should().BeTrue();
        meta.HeaderTable.Columns[0].DefaultValue.Should().BeNull();
        meta.HeaderTable.Columns[1].DictCode.Should().Be("po_type_dict");
        meta.HeaderTable.Columns[1].DefaultValue.Should().Be("normal");

        meta.DetailTables.Should().ContainSingle();
        meta.DetailTables[0].Role.Should().Be(LcTableRole.Detail);
        meta.DetailTables[0].PhysicalName.Should().Be("lc_purchase_order_items");
        meta.DetailTables[0].HasAuditColumns.Should().BeFalse();
    }

    [Fact]
    public void Validate_ShouldEnforceStatusFieldsActionsAndRuleRefConstraints()
    {
        var config = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "wp3_invalid",
                Name = "WP3校验失败用例",
                Category = "invalid_cat",
                Storage = "auto",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "tab"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "plain_col", Label = "普通列", DataType = "string", Length = 64, Control = "input" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "明细",
                    Kind = "invalid_kind",
                    Fields =
                    [
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Slot = "bad-slot!" }
                    ]
                }
            ],
            StatusFields =
            [
                new StatusFieldConfig
                {
                    Code = "plain_col",
                    Label = "与单头冲突",
                    Initial = "missing_init",
                    Values =
                    [
                        new StatusValueConfig { Code = "a", Label = "A" },
                        new StatusValueConfig { Code = "a", Label = "A重复" }
                    ],
                    Transitions =
                    [
                        new StatusTransitionConfig
                        {
                            From = ["non_exist"],
                            To = "non_exist_to",
                            By = new StatusTransitionTriggerConfig()
                        }
                    ]
                }
            ],
            Actions = new PageActionCollection
            {
                new PageActionConfig { Code = "act1", Label = "操作1", Scope = "bad_scope", Handler = "builtin.unknown", Permission = "bad_perm" }
            },
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_bad_ref",
                    Type = "validate",
                    Scope = RuleScope.ForDetail("lines"),
                    Field = "non_exist_field",
                    Level = "fatal",
                    Stages = ["unknown_stage"],
                    Logic = JsonDocument.Parse("""{"==":[{"var":"ref.plain_col.name"},"x"]}""").RootElement
                }
            ]
        };

        var errors = PageConfigValidator.Validate(config);
        var codes = errors.Select(e => e.Code).ToHashSet(StringComparer.Ordinal);
        codes.Should().Contain(
        [
            "INVALID_ENUM",
            "INVALID_SLOT",
            "DUPLICATE_CODE",
            "INVALID_STATUS_INITIAL",
            "INVALID_STATUS_TRANSITION",
            "INVALID_ACTION_HANDLER",
            "INVALID_RULE_TARGET",
            "UNKNOWN_FIELD_REF"
        ]);
    }

    [Fact]
    public void ValidateAgainstSystemSource_ShouldProtectSystemFieldsAndRestrictComputeAndActions()
    {
        var source = new DemoOrderSystemPageSource();

        // 1. 合法系统绑定配置（保留系统字段约束 + 新增扩展字段 + 计算规则只写扩展字段）
        var validConfig = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "demo_order_page",
                Name = "演示销售订单",
                Category = "business",
                Storage = "system",
                SystemSource = "demo_order",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 64, Control = "serial", Required = true },
                    new FieldConfig { Code = "customer_name", Label = "客户名称", DataType = "string", Length = 120, Control = "input", Required = true },
                    new FieldConfig { Code = "project_code", Label = "项目编码", DataType = "string", Length = 50, Control = "input" },
                    new FieldConfig { Code = "ext_summary", Label = "汇总说明", DataType = "string", Length = 100, Control = "input" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "订单明细",
                    Fields =
                    [
                        new FieldConfig { Code = "item_name", Label = "品名", DataType = "string", Length = 120, Control = "input", Required = true },
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                        new FieldConfig { Code = "unit_price", Label = "单价", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                        new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 18, Scale = 2, Control = "money", Required = false },
                        new FieldConfig { Code = "tax_amount", Label = "税额", DataType = "decimal", Precision = 18, Scale = 2, Control = "money" }
                    ]
                }
            ],
            Actions = new PageActionCollection
            {
                new PageActionConfig { Code = "new", Label = "新增", Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
                new PageActionConfig { Code = "view", Label = "查看", Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
                new PageActionConfig { Code = "trace", Label = "上查下查", Scope = "detailToolbar", Handler = "builtin.trace", Permission = "select", Enabled = true }
            },
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_ext_tax",
                    Type = "compute",
                    Scope = RuleScope.ForDetail("lines"),
                    Target = "tax_amount",
                    Logic = JsonDocument.Parse("""{"*":[{"var":"amount"},0.13]}""").RootElement
                }
            ]
        };

        PageConfigValidator.Validate(validConfig).Should().BeEmpty();
        PageConfigValidator.ValidateAgainstSystemSource(validConfig, source).Should().BeEmpty();

        // 2. 违规：修改系统字段类型/长度/取消必填、计算规则指向系统字段、未声明动作与业务状态
        var invalidConfig = new PageConfig
        {
            Basic = validConfig.Basic,
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 32, Control = "serial", Required = false },
                    new FieldConfig { Code = "customer_name", Label = "客户名称", DataType = "text", Control = "textarea", Required = true }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "订单明细",
                    Fields =
                    [
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal", Required = true },
                        new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 18, Scale = 2, Control = "money" }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "extra_detail",
                    Title = "不存在的系统明细",
                    Fields = [new FieldConfig { Code = "x", Label = "X", DataType = "string", Control = "input" }]
                }
            ],
            StatusFields =
            [
                new StatusFieldConfig
                {
                    Code = "undeclared_status",
                    Label = "未声明状态",
                    Initial = "a",
                    Values = [new StatusValueConfig { Code = "a", Label = "A" }]
                }
            ],
            Actions = new PageActionCollection
            {
                new PageActionConfig { Code = "custom_hack", Label = "越权动作", Scope = "toolbar", Handler = "plugin.hack", Permission = "other", Enabled = true }
            },
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r_sys_compute",
                    Type = "compute",
                    Scope = RuleScope.ForDetail("lines"),
                    Target = "amount",
                    Logic = JsonDocument.Parse("""{"*":[{"var":"qty"},10]}""").RootElement
                }
            ]
        };

        var sysErrors = PageConfigValidator.ValidateAgainstSystemSource(invalidConfig, source);
        var sysCodes = sysErrors.Select(e => e.Code).ToHashSet(StringComparer.Ordinal);
        sysCodes.Should().Contain(
        [
            "SYSTEM_FIELD_IMMUTABLE",
            "SYSTEM_DETAIL_NOT_FOUND",
            "SYSTEM_FIELD_COMPUTE_FORBIDDEN",
            "SYSTEM_ACTION_NOT_ALLOWED",
            "SYSTEM_STATUS_FIELD_NOT_ALLOWED"
        ]);
    }
}
