using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.Warehouse.Opening;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Architecture;

public sealed partial class DocumentArchitectureTests
{
    private static readonly string[] ForbiddenBusinessDocTypeLiterals =
    [
        "purchase_order",
        "purchase_receipt",
        "purchase_return",
        "delivery_note",
        "receive_order",
        "iqc_order",
        "sales_order",
        "sales_delivery",
        "sales_return",
        "other_inbound",
        "other_outbound",
        "move_order",
        "transfer_order",
        "transfer_out",
        "transfer_in",
        "scrap_order",
        "stocktake",
        "stocktake_diff",
        "stocktake_adjust"
    ];

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex ValidSqlIdentRegex();

    [Fact]
    public void DocumentKernel_Core_SystemBinding_And_Gates_MustNotContainSpecificBusinessDocTypeLiterals()
    {
        var repoRoot = LocateRepositoryRoot();
        var docRoot = Path.Combine(repoRoot, "server", "Admin.Server", "Features", "Documents");
        var targetDirs = new[]
        {
            Path.Combine(docRoot, "Core"),
            Path.Combine(docRoot, "SystemBinding"),
            Path.Combine(docRoot, "Gates")
        };

        var files = targetDirs
            .SelectMany(d => Directory.Exists(d) ? Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories) : [])
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        files.Should().NotBeEmpty("通用单据内核 Core / SystemBinding / Gates 目录必须存在源码文件");

        var violations = new List<string>();
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            var relPath = Path.GetRelativePath(repoRoot, file);

            foreach (var docCode in ForbiddenBusinessDocTypeLiterals)
            {
                var literalPattern = $"\"{Regex.Escape(docCode)}\"";
                if (Regex.IsMatch(content, literalPattern, RegexOptions.IgnoreCase))
                {
                    violations.Add($"{relPath} 包含具体业务单据字面量 \"{docCode}\"");
                }
            }
        }

        violations.Should().BeEmpty(
            "Spec §12.1：单据内核 Core / SystemBinding / Gates 不得出现任何具体业务单据类型常量或分支判断");
    }

    [Fact]
    public void AllRegisteredDocTypeDefinitions_MustHaveResolvableGates_AndValidTablesStatesAndNumberRule()
    {
        var services = new ServiceCollection();
        services.Configure<DatabaseOptions>(opt =>
        {
            opt.DbType = "Sqlite";
            opt.ConnectionString = $"Data Source=doc_arch_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        });
        services.AddMemoryCache();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ICurrentUser, NullCurrentUser>();
        services.AddScoped<ICurrentTenant, TenantContext>();
        services.AddScoped<IDataScopeContext, DataScopeContext>();
        services.AddSingleton<IPermissionProvider, EmptyPermissionProvider>();
        services.AddSingleton<IDbLockManager, DbLockManager>();
        services.AddSingleton<IBackgroundLogQueue, ChannelBackgroundLogQueue>();
        services.AddAdminSqlSugar();

        services.AddScoped<IParamResolver, ParamResolver>();
        services.AddScoped<ISerialNumberGenerator>(sp =>
            new SerialNumberGenerator(sp.GetRequiredService<ISqlSugarClient>(), TimeProvider.System));
        services.AddScoped<IBarcodePostingApplier, BarcodePostingApplier>();
        services.AddScoped<IScanResolverService, ScanResolverService>();
        services.AddScoped<IInventoryPostingKernel, InventoryPostingKernel>();
        services.AddScoped<IStockExecution, StockExecutionService>();
        services.AddScoped<IUomConversionService, UomConversionService>();
        services.AddScoped<ILocationFreezeChecker, DefaultLocationFreezeChecker>();
        services.AddScoped<IFifoService, FifoService>();
        services.AddScoped<IInventoryFreezeService, InventoryFreezeService>();

        services.AddSingleton<IDocTypeDefinitionProvider, SampleArchDocTypeProvider>();
        services.AddOpeningServices();
        services.AddDocumentKernelServices();

        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<IDocTypeRegistry>();
        var gates = scope.ServiceProvider.GetServices<IDocumentGate>()
            .Select(g => g.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var definitions = registry.GetAll();
        definitions.Should().NotBeEmpty();

        foreach (var def in definitions)
        {
            def.Code.Should().NotBeNullOrWhiteSpace();
            def.Name.Should().NotBeNullOrWhiteSpace();
            def.NumberRule.Should().NotBeNullOrWhiteSpace($"单据类型 '{def.Code}' 必须声明 NumberRule");

            ValidSqlIdentRegex().IsMatch(def.Tables.HeaderTable).Should().BeTrue($"单据类型 '{def.Code}' HeaderTable 无效");
            ValidSqlIdentRegex().IsMatch(def.Tables.LineTable).Should().BeTrue($"单据类型 '{def.Code}' LineTable 无效");
            if (!string.IsNullOrWhiteSpace(def.Tables.BarcodeTable))
            {
                ValidSqlIdentRegex().IsMatch(def.Tables.BarcodeTable).Should().BeTrue($"单据类型 '{def.Code}' BarcodeTable 无效");
            }

            def.States.Transitions.Should().NotBeEmpty($"单据类型 '{def.Code}' 状态机不能为空");
            foreach (var (action, rule) in def.States.Transitions)
            {
                rule.AllowedFromStatuses.Should().NotBeEmpty($"单据类型 '{def.Code}' 动作 {action} 必须有前置状态");
                rule.AllowedFromStatuses.Should().OnlyContain(s => DocStatuses.IsValid(s));
                if (rule.TargetStatus.HasValue)
                {
                    DocStatuses.IsValid(rule.TargetStatus.Value).Should().BeTrue();
                }
            }

            foreach (var gateBinding in def.Gates)
            {
                gates.Should().Contain(
                    gateBinding.GateCode,
                    $"单据类型 '{def.Code}' 声明的门禁 '{gateBinding.GateCode}' 未在 DI 中注册");
            }
        }
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "server", "Admin.Server", "Features", "Documents")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("无法从测试运行目录向上定位仓库根目录");
    }

    private sealed class NullCurrentUser : ICurrentUser
    {
        public long? UserId => 1L;
        public long? TenantId => 1L;
        public long? OrgId => 1L;
        public string? Account => "arch_test";
        public string? Client => "web";
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => true;
        public bool IsTenantAdmin => true;
        public string? Jti => "arch-jti";
    }

    private sealed class SampleArchDocTypeProvider : IDocTypeDefinitionProvider
    {
        public IEnumerable<DocTypeDefinition> GetDefinitions()
        {
            yield return new DocTypeDefinition(
                Code: "arch_sample_doc",
                Name: "架构校验样例单据",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables("arch_hdr", "arch_line", "arch_bc"),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots: [new QtySlotSpec("qty", "qty", "数量", IsTotalTarget: true)],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Execute] = new(PostingMode: DocPostingMode.None)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.SameWarehouseOnly),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.DiffWarehouseRequired),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                    new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                    new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                    new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
                ],
                Extensions: [],
                NumberRule: "arch_sample_no");
        }
    }
}
