using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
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
            "updated_by", "updated_at", "is_deleted", "row_version",
            "doc_status", "confirmed_by", "confirmed_at", "audited_by", "audited_at",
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
}
