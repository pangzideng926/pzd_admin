using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.MasterData.SystemBinding.Core;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class MasterDataCoreBindingTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class ToggleableMaterialUsageProvider : IMaterialControlTypeUsageProvider
    {
        public HashSet<long> BlockedMaterialIds { get; } = [];

        public Task<MaterialControlTypeUsageResult> CheckUsageAsync(
            long materialId,
            string currentControlType,
            string targetControlType,
            CancellationToken ct = default)
        {
            if (BlockedMaterialIds.Contains(materialId))
            {
                return Task.FromResult(new MaterialControlTypeUsageResult(
                    true,
                    "物料已有库存或条码使用痕迹，请先清空库存后再修改管控类型"));
            }

            return Task.FromResult(new MaterialControlTypeUsageResult(false));
        }
    }

    private sealed class MasterDataBindingAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }
        public ToggleableMaterialUsageProvider UsageProvider { get; } = new();

        public MasterDataBindingAppFactory()
        {
            Factory = _baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:SeedOnStartup"] = "true"
                    });
                });

                builder.ConfigureServices(services =>
                {
                    services.TryAddScoped<IMasterDataReferenceGuard, MasterDataReferenceGuard>();
                    services.TryAddScoped<IMaterialControlTypeChangeGuard, DefaultMaterialControlTypeChangeGuard>();
                    services.TryAddScoped<ILocationFreezeChecker, DefaultLocationFreezeChecker>();
                    services.TryAddScoped<IMaterialQueries, MaterialQueries>();
                    services.TryAddScoped<IWarehouseQueries, WarehouseQueries>();
                    services.TryAddScoped<IPartnerQueries, PartnerQueries>();
                    services.TryAddScoped<IUomConversionService, UomConversionService>();
                    services.TryAddScoped<ISceneLocationQueryService, SceneLocationQueryService>();
                    services.TryAddScoped<IBomQueryService, BomQueryService>();
                    services.AddSingleton<IMaterialControlTypeUsageProvider>(UsageProvider);

                    var coreBindingTypes = typeof(MdMaterialSystemPageSource).Assembly
                        .GetTypes()
                        .Where(t => t is { IsAbstract: false, IsInterface: false }
                                    && t.Namespace == typeof(MdMaterialSystemPageSource).Namespace);

                    foreach (var type in coreBindingTypes)
                    {
                        if (typeof(ISystemPageSource).IsAssignableFrom(type))
                        {
                            services.AddScoped(typeof(ISystemPageSource), type);
                        }
                        if (typeof(ISystemPageWriter).IsAssignableFrom(type))
                        {
                            services.AddScoped(typeof(ISystemPageWriter), type);
                        }
                    }
                });
            });

            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            MasterDataSchemaMigrator.InitializeTables(db);
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { tenantCode = "default", account = "admin", password = "Admin@123" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<string> CreateAndPublishPageAsync(HttpClient client, string token, PageConfig config)
    {
        string? pageId = null;
        var isPublished = false;
        var allRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages/all", token));
        allRes.StatusCode.Should().Be(HttpStatusCode.OK, await allRes.Content.ReadAsStringAsync());
        var allData = (await allRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        foreach (var item in allData.EnumerateArray())
        {
            if (string.Equals(item.GetProperty("code").GetString(), config.Basic.Code, StringComparison.Ordinal))
            {
                pageId = item.GetProperty("id").GetString();
                isPublished = item.TryGetProperty("publishedVersion", out var pv) && pv.GetInt32() > 0;
                break;
            }
        }

        if (string.IsNullOrEmpty(pageId))
        {
            var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
            createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
            pageId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("data").GetProperty("id").GetString()!;
        }
        else if (isPublished)
        {
            // 已由启动种子发布的系统页面保留既有系统字段，避免最小测试配置覆盖触发 QA #113 系统字段防删校验
            return pageId;
        }

        var pubRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/pages/{pageId}/publish",
            token,
            new { confirmDestructive = false }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return pageId;
    }

    private static async Task<JsonElement> PostRecordAsync(HttpClient client, string token, string pageCode, object body)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}", token, body));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private static PageActionCollection MasterActions() =>
    [
        new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
        new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
        new() { Code = "view", Label = "查看", Sort = 3, Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
        new() { Code = "delete", Label = "删除", Sort = 4, Scope = "batch", Handler = "builtin.delete", Permission = "delete", Enabled = true }
    ];

    private static DataSourceRef OptionsSource(params (string Value, string Label)[] opts) => new()
    {
        Type = "options",
        Options = opts.Select(o => new DataSourceOptionItem
        {
            Value = JsonDocument.Parse(JsonSerializer.Serialize(o.Value)).RootElement,
            Label = o.Label
        }).ToList()
    };

    private static DataSourceRef IntOptionsSource(params (int Value, string Label)[] opts) => new()
    {
        Type = "options",
        Options = opts.Select(o => new DataSourceOptionItem
        {
            Value = JsonDocument.Parse(o.Value.ToString()).RootElement,
            Label = o.Label
        }).ToList()
    };

    private static DataSourceRef PageLookup(string pageCode) => new()
    {
        Type = "page",
        PageCode = pageCode,
        ValueField = "id",
        LabelField = "name"
    };

    private static PageConfig BuildUomConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_uom",
            Name = "计量单位",
            Category = "master",
            Storage = "system",
            SystemSource = "md_uom",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "code", Label = "单位编码", DataType = "string", Length = 32, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true } },
                new FieldConfig { Code = "name", Label = "单位名称", DataType = "string", Length = 64, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true } },
                new FieldConfig { Code = "precision", Label = "小数位精度", DataType = "int", Control = "int", List = new() { Show = true } },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")), List = new() { Show = true } },
                new FieldConfig { Code = "remark", Label = "备注", DataType = "string", Length = 255, Control = "input" }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 10, Client = "All" }
    };

    private static PageConfig BuildUomConversionConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_uom_conversion",
            Name = "全局单位换算",
            Category = "master",
            Storage = "system",
            SystemSource = "md_uom_conversion",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "from_uom_id", Label = "来源单位", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_uom"), List = new() { Show = true } },
                new FieldConfig { Code = "to_uom_id", Label = "目标单位", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_uom"), List = new() { Show = true } },
                new FieldConfig { Code = "rate", Label = "换算率", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")), List = new() { Show = true } },
                new FieldConfig { Code = "remark", Label = "备注", DataType = "string", Length = 255, Control = "input" }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 11, Client = "All" }
    };

    private static PageConfig BuildMaterialCategoryConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_material_category",
            Name = "物料分类",
            Category = "master",
            Storage = "system",
            SystemSource = "md_material_category",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "parent_id", Label = "上级分类", DataType = "string", Length = 32, Control = "lookup", Source = PageLookup("md_material_category") },
                new FieldConfig { Code = "code", Label = "分类编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true } },
                new FieldConfig { Code = "name", Label = "分类名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "tree_path", Label = "树路径", DataType = "string", Length = 500, Control = "input", List = new() { Show = true } },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")) },
                new FieldConfig { Code = "remark", Label = "备注", DataType = "text", Length = 500, Control = "textarea" }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 12, Client = "All" }
    };

    private static PageConfig BuildPartnerConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_partner",
            Name = "往来单位",
            Category = "master",
            Storage = "system",
            SystemSource = "md_partner",
            Layout = "masterDetail",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "code", Label = "单位编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true } },
                new FieldConfig { Code = "name", Label = "单位名称", DataType = "string", Length = 200, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "short_name", Label = "简称", DataType = "string", Length = 100, Control = "input" },
                new FieldConfig { Code = "is_supplier", Label = "是否供应商", DataType = "bool", Control = "switch" },
                new FieldConfig { Code = "is_customer", Label = "是否客户", DataType = "bool", Control = "switch" },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")) }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "contacts",
                Title = "联系人",
                Kind = "edit",
                Fields =
                [
                    new FieldConfig { Code = "name", Label = "姓名", DataType = "string", Length = 64, Control = "input", Required = true },
                    new FieldConfig { Code = "title", Label = "职务", DataType = "string", Length = 64, Control = "input" },
                    new FieldConfig { Code = "phone", Label = "电话", DataType = "string", Length = 32, Control = "input" },
                    new FieldConfig { Code = "email", Label = "邮箱", DataType = "string", Length = 120, Control = "input" },
                    new FieldConfig { Code = "is_default", Label = "是否默认", DataType = "bool", Control = "switch" }
                ]
            }
        ],
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 13, Client = "All" }
    };

    private static PageConfig BuildWarehouseConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_warehouse",
            Name = "仓库",
            Category = "master",
            Storage = "system",
            SystemSource = "md_warehouse",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "code", Label = "仓库编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true } },
                new FieldConfig { Code = "name", Label = "仓库名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "type", Label = "仓库类型", DataType = "string", Length = 32, Control = "select", Required = true, Source = OptionsSource(("normal", "普通"), ("lineside", "线边"), ("outsource", "委外"), ("scrap", "报废"), ("inspect", "待检")), List = new() { Show = true } },
                new FieldConfig { Code = "partner_id", Label = "所属供应商", DataType = "string", Length = 32, Control = "lookup", Source = PageLookup("md_partner") },
                new FieldConfig { Code = "location_required", Label = "启用库位管理", DataType = "bool", Control = "switch", List = new() { Show = true } },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")), List = new() { Show = true } },
                new FieldConfig { Code = "remark", Label = "备注", DataType = "text", Length = 500, Control = "textarea" }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 14, Client = "All" }
    };

    private static PageConfig BuildLocationConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_location",
            Name = "库位",
            Category = "master",
            Storage = "system",
            SystemSource = "md_location",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "warehouse_id", Label = "所属仓库", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_warehouse"), List = new() { Show = true, Condition = true } },
                new FieldConfig { Code = "zone_id", Label = "所属库区", DataType = "string", Length = 32, Control = "input" },
                new FieldConfig { Code = "zone", Label = "库区标识", DataType = "string", Length = 64, Control = "input" },
                new FieldConfig { Code = "code", Label = "库位编码", DataType = "string", Length = 64, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "name", Label = "库位名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "is_default", Label = "是否默认库位", DataType = "bool", Control = "switch", List = new() { Show = true } },
                new FieldConfig { Code = "is_frozen", Label = "是否冻结", DataType = "bool", Control = "switch", List = new() { Show = true } },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")) }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 15, Client = "All" }
    };

    private static PageConfig BuildPackageSpecConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_package_spec",
            Name = "包装规格",
            Category = "master",
            Storage = "system",
            SystemSource = "md_package_spec",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "code", Label = "包装编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true } },
                new FieldConfig { Code = "name", Label = "包装名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "qty_per_pack", Label = "每包数量", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "uom_id", Label = "包装单位", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_uom") },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")) }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 16, Client = "All" }
    };

    private static PageConfig BuildContainerTypeConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "md_container_type",
            Name = "容器类型",
            Category = "master",
            Storage = "system",
            SystemSource = "md_container_type",
            Layout = "single",
            Audit = "none"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "code", Label = "容器编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true } },
                new FieldConfig { Code = "name", Label = "容器名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true } },
                new FieldConfig { Code = "kind", Label = "容器分类", DataType = "string", Length = 32, Control = "select", Required = true, Source = OptionsSource(("pallet", "托盘"), ("tote", "周转箱"), ("carton", "纸箱"), ("other", "其他")) },
                new FieldConfig { Code = "capacity_mode", Label = "容量计算方式", DataType = "string", Length = 32, Control = "select", Required = true, Source = OptionsSource(("barcode_count", "按条码个数"), ("qty", "按数量")) },
                new FieldConfig { Code = "capacity", Label = "最大容量", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                new FieldConfig { Code = "allow_nested", Label = "允许嵌套", DataType = "bool", Control = "switch" },
                new FieldConfig { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")) }
            ]
        },
        Actions = MasterActions(),
        Menu = new PageMenuConfig { ParentId = "0", Sort = 17, Client = "All" }
    };

    private static PageConfig BuildMaterialConfig()
    {
        var headerFields = new List<FieldConfig>
        {
            new() { Code = "code", Label = "品号", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "品名", DataType = "string", Length = 200, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "spec", Label = "规格", DataType = "string", Length = 200, Control = "input", List = new() { Show = true } },
            new() { Code = "category_id", Label = "物料分类", DataType = "string", Length = 32, Control = "lookup", Source = PageLookup("md_material_category"), List = new() { Show = true } },
            new() { Code = "source", Label = "来源", DataType = "string", Length = 32, Control = "select", Required = true, Source = OptionsSource(("purchase", "采购"), ("self_made", "自制"), ("outsource", "委外")), List = new() { Show = true } },
            new() { Code = "control_type", Label = "管控类型", DataType = "string", Length = 16, Control = "select", Required = true, Source = OptionsSource(("unit", "单品"), ("item", "品号"), ("lot", "批号")), List = new() { Show = true } },
            new() { Code = "stock_uom_id", Label = "库存单位", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_uom"), List = new() { Show = true } },
            new() { Code = "default_warehouse_id", Label = "预设仓库", DataType = "string", Length = 32, Control = "lookup", Source = PageLookup("md_warehouse") },
            new() { Code = "default_location_id", Label = "预设库位", DataType = "string", Length = 32, Control = "lookup", Source = PageLookup("md_location") },
            new() { Code = "inspect_mode", Label = "来料检验方式", DataType = "string", Length = 16, Control = "select", Required = true, Source = OptionsSource(("exempt", "免检"), ("required", "需检"), ("strict", "严控")) },
            new() { Code = "safety_stock", Label = "安全库存", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal" },
            new() { Code = "status", Label = "状态", DataType = "int", Control = "select", Source = IntOptionsSource((1, "启用"), (0, "停用")), List = new() { Show = true } }
        };

        return new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "md_material",
                Name = "物料主数据",
                Category = "master",
                Storage = "system",
                SystemSource = "md_material",
                Layout = "masterDetail",
                Audit = "none"
            },
            Header = new PageHeaderConfig { Columns = 3, Fields = headerFields },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "uoms",
                    Title = "单位换算",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "uom_id", Label = "换算单位", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_uom") },
                        new FieldConfig { Code = "rate", Label = "换算率", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "partners",
                    Title = "往来料号",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "partner_id", Label = "往来单位", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_partner") },
                        new FieldConfig { Code = "partner_material_code", Label = "往来料号", DataType = "string", Length = 64, Control = "input", Required = true },
                        new FieldConfig { Code = "partner_material_name", Label = "往来品名", DataType = "string", Length = 200, Control = "input" }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "locations",
                    Title = "场景默认仓位",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "scene_code", Label = "适用场景", DataType = "string", Length = 32, Control = "select", Required = true, Source = OptionsSource(("inbound", "入库推荐"), ("issue", "发料"), ("return", "退料")) },
                        new FieldConfig { Code = "priority", Label = "优先级", DataType = "int", Control = "int", Required = true },
                        new FieldConfig { Code = "warehouse_id", Label = "仓库", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_warehouse") },
                        new FieldConfig { Code = "location_id", Label = "库位", DataType = "string", Length = 32, Control = "lookup", Source = PageLookup("md_location") }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "packages",
                    Title = "包装规格",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "package_spec_id", Label = "包装规格", DataType = "string", Length = 32, Control = "lookup", Required = true, Source = PageLookup("md_package_spec") },
                        new FieldConfig { Code = "is_default", Label = "是否默认", DataType = "bool", Control = "switch" }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "inspects",
                    Title = "检验配置",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "inspect_item_id", Label = "检验项目", DataType = "string", Length = 32, Control = "input", Required = true },
                        new FieldConfig { Code = "sampling_mode", Label = "抽样方式", DataType = "string", Length = 16, Control = "select", Required = true, Source = OptionsSource(("fixed", "固定数量"), ("percent", "百分比")) },
                        new FieldConfig { Code = "sampling_value", Label = "抽样数值", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true }
                    ]
                }
            ],
            Actions = MasterActions(),
            Menu = new PageMenuConfig { ParentId = "0", Sort = 18, Client = "All" }
        };
    }

    [Fact]
    public async Task SystemSourcesRegistry_ShouldExposeAllNineCoreSources()
    {
        using var app = new MasterDataBindingAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        var res = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/system-sources", token));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var data = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

        var codes = data.EnumerateArray().Select(x => x.GetProperty("code").GetString()!).ToList();
        codes.Should().Contain(
        [
            "md_material",
            "md_material_category",
            "md_uom",
            "md_uom_conversion",
            "md_warehouse",
            "md_location",
            "md_partner",
            "md_package_spec",
            "md_container_type"
        ]);

        var materialSource = data.EnumerateArray().First(x => x.GetProperty("code").GetString() == "md_material");
        var detailCodes = materialSource.GetProperty("detailTables").EnumerateArray()
            .Select(d => d.GetProperty("code").GetString()!)
            .ToList();
        detailCodes.Should().BeEquivalentTo(["uoms", "partners", "locations", "packages", "inspects"]);
    }

    [Fact]
    public async Task MdWarehouse_LocationRequiredFalse_ShouldAutoGenerateDefaultLocation()
    {
        using var app = new MasterDataBindingAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        await CreateAndPublishPageAsync(client, token, BuildPartnerConfig());
        await CreateAndPublishPageAsync(client, token, BuildWarehouseConfig());
        await CreateAndPublishPageAsync(client, token, BuildLocationConfig());

        // 1. location_required = false 新增时自动生成 DEFAULT 默认库位
        var wh1 = await PostRecordAsync(client, token, "md_warehouse", new
        {
            code = "WH-FLAT",
            name = "平库一号",
            type = "normal",
            location_required = false,
            status = 1
        });
        var wh1Id = long.Parse(wh1.GetProperty("id").GetString()!);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var locs = await db.Queryable<MdLocation>().Where(l => l.WarehouseId == wh1Id).ToListAsync();
                locs.Should().ContainSingle(l => l.Code == "DEFAULT" && l.IsDefault && l.Status == MasterDataStatus.Enabled);
            }
        }

        // 2. 先以 location_required = true 新增，再更新为 false，也应自动补全 DEFAULT 库位
        var wh2 = await PostRecordAsync(client, token, "md_warehouse", new
        {
            code = "WH-RACK",
            name = "货架仓",
            type = "normal",
            location_required = true,
            status = 1
        });
        var wh2IdStr = wh2.GetProperty("id").GetString()!;
        var wh2Id = long.Parse(wh2IdStr);

        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_warehouse/{wh2IdStr}", token, new
        {
            version = 1,
            code = "WH-RACK",
            name = "货架仓-改平库",
            type = "normal",
            location_required = false,
            status = 1
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var locs = await db.Queryable<MdLocation>().Where(l => l.WarehouseId == wh2Id).ToListAsync();
                locs.Should().ContainSingle(l => l.Code == "DEFAULT" && l.IsDefault);
            }
        }

        // 3. 仓库下已有库位时，删除仓库被 MasterDataReferenceGuard 拒绝 (422)
        var delWhRes = await client.SendAsync(Authorized(
            HttpMethod.Delete,
            "/api/v1/lc/md_warehouse",
            token,
            new { ids = new[] { wh1.GetProperty("id").GetString()! } }));
        delWhRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task MdMaterial_DetailTabs_ExtBrandPublish_ControlTypeGuard_And_ReferenceGuard_ShouldWork()
    {
        using var app = new MasterDataBindingAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        await CreateAndPublishPageAsync(client, token, BuildUomConfig());
        await CreateAndPublishPageAsync(client, token, BuildMaterialCategoryConfig());
        await CreateAndPublishPageAsync(client, token, BuildPartnerConfig());
        await CreateAndPublishPageAsync(client, token, BuildWarehouseConfig());
        await CreateAndPublishPageAsync(client, token, BuildLocationConfig());
        await CreateAndPublishPageAsync(client, token, BuildPackageSpecConfig());
        var materialPageId = await CreateAndPublishPageAsync(client, token, BuildMaterialConfig());

        // 准备前置主数据：单位、分类、往来单位、仓库（自动生成 DEFAULT 库位）、包装规格、检验项目
        var uomPcs = await PostRecordAsync(client, token, "md_uom", new { code = "PCS", name = "件", precision = 0, status = 1 });
        var uomBox = await PostRecordAsync(client, token, "md_uom", new { code = "BOX", name = "箱", precision = 0, status = 1 });
        var pcsId = uomPcs.GetProperty("id").GetString()!;
        var boxId = uomBox.GetProperty("id").GetString()!;

        var cat = await PostRecordAsync(client, token, "md_material_category", new { code = "RAW", name = "原材料", sort = 1, status = 1 });
        var catId = cat.GetProperty("id").GetString()!;

        var partner = await PostRecordAsync(client, token, "md_partner", new
        {
            code = "SUP001",
            name = "华东精密供应商",
            is_supplier = true,
            is_customer = false,
            status = 1,
            contacts = new[] { new { name = "李工", phone = "13800001111", is_default = true } }
        });
        var partnerId = partner.GetProperty("id").GetString()!;

        var wh = await PostRecordAsync(client, token, "md_warehouse", new
        {
            code = "WH-MAIN",
            name = "主原料仓",
            type = "normal",
            location_required = false,
            status = 1
        });
        var whId = wh.GetProperty("id").GetString()!;

        var locPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_location/page", token, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "warehouse_id", op = "eq", value = whId } }
        }));
        locPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var defaultLocId = (await locPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items")[0].GetProperty("id").GetString()!;

        var pkg = await PostRecordAsync(client, token, "md_package_spec", new
        {
            code = "PKG-BOX-10",
            name = "10件装盒",
            qty_per_pack = 10m,
            uom_id = pcsId,
            status = 1
        });
        var pkgId = pkg.GetProperty("id").GetString()!;

        long inspectItemId = SnowFlakeSingle.Instance.NextId();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var whEntity = await db.Queryable<MdWarehouse>().Where(w => w.Id == long.Parse(whId)).FirstAsync();
                await db.Insertable(new QmInspectItem
                {
                    Id = inspectItemId,
                    TenantId = whEntity.TenantId,
                    Code = "INS-DIM",
                    Name = "尺寸检验",
                    Kind = InspectItemKinds.Measure,
                    Status = MasterDataStatus.Enabled
                }).ExecuteCommandAsync();
            }
        }

        // 1. 创建带 5 个明细页签的物料
        var created = await PostRecordAsync(client, token, "md_material", new
        {
            code = "MAT-1001",
            name = "高精度轴承",
            spec = "6205-2RS",
            category_id = catId,
            source = "purchase",
            control_type = "lot",
            stock_uom_id = pcsId,
            default_warehouse_id = whId,
            default_location_id = defaultLocId,
            inspect_mode = "required",
            safety_stock = 100m,
            status = 1,
            uoms = new[] { new { uom_id = boxId, rate = 12m } },
            partners = new[] { new { partner_id = partnerId, partner_material_code = "SUP-MAT-01", partner_material_name = "轴承甲" } },
            locations = new[] { new { scene_code = "inbound", priority = 1, warehouse_id = whId, location_id = defaultLocId } },
            packages = new[] { new { package_spec_id = pkgId, is_default = true } },
            inspects = new[] { new { inspect_item_id = inspectItemId.ToString(), sampling_mode = "percent", sampling_value = 10m } }
        });

        var matIdStr = created.GetProperty("id").GetString()!;
        var matId = long.Parse(matIdStr);
        created.GetProperty("version").GetInt32().Should().Be(1);
        created.GetProperty("uoms").GetArrayLength().Should().Be(1);
        created.GetProperty("partners").GetArrayLength().Should().Be(1);
        created.GetProperty("locations").GetArrayLength().Should().Be(1);
        created.GetProperty("packages").GetArrayLength().Should().Be(1);
        created.GetProperty("inspects").GetArrayLength().Should().Be(1);

        // 2. 查询详情与更新明细页签
        var getRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/md_material/{matIdStr}", token));
        getRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetched = (await getRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        fetched.GetProperty("uoms")[0].GetProperty("rate").GetDecimal().Should().Be(12m);

        var updMatRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_material/{matIdStr}", token, new
        {
            version = 1,
            code = "MAT-1001",
            name = "高精度轴承-升级版",
            spec = "6205-2RS",
            category_id = catId,
            source = "purchase",
            control_type = "lot",
            stock_uom_id = pcsId,
            default_warehouse_id = whId,
            default_location_id = defaultLocId,
            inspect_mode = "strict",
            safety_stock = 150m,
            status = 1,
            uoms = new[] { new { uom_id = boxId, rate = 24m } },
            partners = new[] { new { partner_id = partnerId, partner_material_code = "SUP-MAT-01-V2", partner_material_name = "轴承乙" } },
            locations = new[] { new { scene_code = "inbound", priority = 1, warehouse_id = whId, location_id = defaultLocId } },
            packages = new[] { new { package_spec_id = pkgId, is_default = true } },
            inspects = new[] { new { inspect_item_id = inspectItemId.ToString(), sampling_mode = "fixed", sampling_value = 5m } }
        }));
        updMatRes.StatusCode.Should().Be(HttpStatusCode.OK, await updMatRes.Content.ReadAsStringAsync());
        var updatedMat = (await updMatRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        updatedMat.GetProperty("version").GetInt32().Should().Be(2);
        updatedMat.GetProperty("uoms")[0].GetProperty("rate").GetDecimal().Should().Be(24m);

        // 3. 添加 ext_brand 扩展列并重新发布后，运行时可读写与按 ext_brand 过滤
        var matPageRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{materialPageId}", token));
        matPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await matPageRes.Content.ReadAsStringAsync());
        var matPageConfig = (await matPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("config").Deserialize<PageConfig>(JsonOptions)!;
        if (!matPageConfig.Header.Fields.Any(f => string.Equals(f.Code, "ext_brand", StringComparison.OrdinalIgnoreCase)))
        {
            matPageConfig.Header.Fields.Add(new FieldConfig
            {
                Code = "ext_brand",
                Label = "品牌",
                DataType = "string",
                Length = 64,
                Control = "input",
                List = new FieldListConfig { Show = true, Condition = true, Sortable = true }
            });
        }

        var updPageRes = await client.SendAsync(Authorized(
            HttpMethod.Put,
            $"/api/v1/lc/pages/{materialPageId}",
            token,
            new { config = matPageConfig }));
        updPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await updPageRes.Content.ReadAsStringAsync());

        var repubRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/pages/{materialPageId}/publish",
            token,
            new { confirmDestructive = false }));
        repubRes.StatusCode.Should().Be(HttpStatusCode.OK, await repubRes.Content.ReadAsStringAsync());

        var updExtRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_material/{matIdStr}", token, new
        {
            version = 2,
            code = "MAT-1001",
            name = "高精度轴承-升级版",
            spec = "6205-2RS",
            category_id = catId,
            source = "purchase",
            control_type = "lot",
            stock_uom_id = pcsId,
            default_warehouse_id = whId,
            default_location_id = defaultLocId,
            inspect_mode = "strict",
            safety_stock = 150m,
            status = 1,
            ext_brand = "SKF",
            uoms = new[] { new { uom_id = boxId, rate = 24m } },
            partners = new[] { new { partner_id = partnerId, partner_material_code = "SUP-MAT-01-V2", partner_material_name = "轴承乙" } },
            locations = new[] { new { scene_code = "inbound", priority = 1, warehouse_id = whId, location_id = defaultLocId } },
            packages = new[] { new { package_spec_id = pkgId, is_default = true } },
            inspects = new[] { new { inspect_item_id = inspectItemId.ToString(), sampling_mode = "fixed", sampling_value = 5m } }
        }));
        updExtRes.StatusCode.Should().Be(HttpStatusCode.OK, await updExtRes.Content.ReadAsStringAsync());
        var updatedExt = (await updExtRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        updatedExt.GetProperty("version").GetInt32().Should().Be(3);
        updatedExt.GetProperty("ext_brand").GetString().Should().Be("SKF");

        var queryExtRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_material/page", token, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "ext_brand", op = "eq", value = "SKF" } }
        }));
        queryExtRes.StatusCode.Should().Be(HttpStatusCode.OK, await queryExtRes.Content.ReadAsStringAsync());
        var extItems = (await queryExtRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        extItems.GetArrayLength().Should().Be(1);
        extItems[0].GetProperty("ext_brand").GetString().Should().Be("SKF");

        // 4. 存在使用痕迹时，变更 control_type 应被 IMaterialControlTypeChangeGuard 拒绝 (422)
        app.UsageProvider.BlockedMaterialIds.Add(matId);
        var changeControlRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_material/{matIdStr}", token, new
        {
            version = 3,
            code = "MAT-1001",
            name = "高精度轴承-升级版",
            source = "purchase",
            control_type = "item",
            stock_uom_id = pcsId,
            inspect_mode = "strict",
            status = 1,
            ext_brand = "SKF"
        }));
        changeControlRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. 删除被引用的基础数据（单位、物料分类、往来单位、默认库位）应被 MasterDataReferenceGuard 拒绝 (422)
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_uom", token, new { ids = new[] { pcsId } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_material_category", token, new { ids = new[] { catId } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_partner", token, new { ids = new[] { partnerId } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_location", token, new { ids = new[] { defaultLocId } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task MdUomConversion_MdLocation_CategoryTree_Partner_And_ContainerType_ValidationsAndCrud_ShouldWork()
    {
        using var app = new MasterDataBindingAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        await CreateAndPublishPageAsync(client, token, BuildUomConfig());
        await CreateAndPublishPageAsync(client, token, BuildUomConversionConfig());
        await CreateAndPublishPageAsync(client, token, BuildMaterialCategoryConfig());
        await CreateAndPublishPageAsync(client, token, BuildPartnerConfig());
        await CreateAndPublishPageAsync(client, token, BuildWarehouseConfig());
        await CreateAndPublishPageAsync(client, token, BuildLocationConfig());
        await CreateAndPublishPageAsync(client, token, BuildContainerTypeConfig());

        // 1. 计量单位 precision 合法性与全局换算校验
        var badPrecisionRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_uom", token, new
        {
            code = "BAD",
            name = "非法单位",
            precision = 8,
            status = 1
        }));
        badPrecisionRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var kg = await PostRecordAsync(client, token, "md_uom", new { code = "KG", name = "千克", precision = 3, status = 1 });
        var g = await PostRecordAsync(client, token, "md_uom", new { code = "G", name = "克", precision = 0, status = 1 });
        var kgId = kg.GetProperty("id").GetString()!;
        var gId = g.GetProperty("id").GetString()!;

        // 同单位不可换算
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_uom_conversion", token, new
        {
            from_uom_id = kgId,
            to_uom_id = kgId,
            rate = 1m,
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // rate <= 0 拒绝
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_uom_conversion", token, new
        {
            from_uom_id = kgId,
            to_uom_id = gId,
            rate = 0m,
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 正常创建换算
        var conv = await PostRecordAsync(client, token, "md_uom_conversion", new
        {
            from_uom_id = kgId,
            to_uom_id = gId,
            rate = 1000m,
            status = 1
        });
        var convIdStr = conv.GetProperty("id").GetString()!;

        // 双向重复检查（反向 G -> KG 也应被拒绝）
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_uom_conversion", token, new
        {
            from_uom_id = gId,
            to_uom_id = kgId,
            rate = 0.001m,
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 更新与删除换算
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_uom_conversion/{convIdStr}", token, new
        {
            version = 1,
            from_uom_id = kgId,
            to_uom_id = gId,
            rate = 1000.0m,
            remark = "标准十进制",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_uom_conversion", token, new { ids = new[] { convIdStr } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. 物料分类防自我父级与循环父级
        var rootCat = await PostRecordAsync(client, token, "md_material_category", new { code = "ELEC", name = "电子料", status = 1 });
        var rootId = rootCat.GetProperty("id").GetString()!;
        var childCat = await PostRecordAsync(client, token, "md_material_category", new { parent_id = rootId, code = "IC", name = "芯片", status = 1 });
        var childId = childCat.GetProperty("id").GetString()!;

        // 自我父级拒绝
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_material_category/{rootId}", token, new
        {
            version = 1,
            parent_id = rootId,
            code = "ELEC",
            name = "电子料",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 循环父级拒绝（root -> child -> root）
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_material_category/{rootId}", token, new
        {
            version = 1,
            parent_id = childId,
            code = "ELEC",
            name = "电子料",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 库位仓库/库区一致性与冻结保护
        var whA = await PostRecordAsync(client, token, "md_warehouse", new { code = "WH-A", name = "A仓", type = "normal", location_required = true, status = 1 });
        var whB = await PostRecordAsync(client, token, "md_warehouse", new { code = "WH-B", name = "B仓", type = "normal", location_required = true, status = 1 });
        var whAId = long.Parse(whA.GetProperty("id").GetString()!);
        var whBId = long.Parse(whB.GetProperty("id").GetString()!);

        long zoneBId = SnowFlakeSingle.Instance.NextId();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var whEntity = await db.Queryable<MdWarehouse>().Where(w => w.Id == whBId).FirstAsync();
                await db.Insertable(new MdZone
                {
                    Id = zoneBId,
                    TenantId = whEntity.TenantId,
                    WarehouseId = whBId,
                    Code = "ZB-01",
                    Name = "B仓一区",
                    Status = MasterDataStatus.Enabled
                }).ExecuteCommandAsync();
            }
        }

        // 跨仓库引用库区拒绝 (422)
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_location", token, new
        {
            warehouse_id = whAId.ToString(),
            zone_id = zoneBId.ToString(),
            code = "A-01-01",
            name = "A仓一排一号",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 冻结库位不能设为默认 (422)
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_location", token, new
        {
            warehouse_id = whBId.ToString(),
            zone_id = zoneBId.ToString(),
            code = "B-01-01",
            name = "B仓冻结默认位",
            is_default = true,
            is_frozen = true,
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 正常创建冻结库位并验证禁止删除 (422)
        var frozenLoc = await PostRecordAsync(client, token, "md_location", new
        {
            warehouse_id = whBId.ToString(),
            zone_id = zoneBId.ToString(),
            code = "B-01-02",
            name = "B仓冻结库位",
            is_default = false,
            is_frozen = true,
            status = 1
        });
        var frozenLocIdStr = frozenLoc.GetProperty("id").GetString()!;

        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_location", token, new { ids = new[] { frozenLocIdStr } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 解冻后允许删除
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_location/{frozenLocIdStr}", token, new
        {
            version = 1,
            warehouse_id = whBId.ToString(),
            zone_id = zoneBId.ToString(),
            code = "B-01-02",
            name = "B仓已解冻库位",
            is_default = false,
            is_frozen = false,
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_location", token, new { ids = new[] { frozenLocIdStr } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. 往来单位角色校验与容器类型校验
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_partner", token, new
        {
            code = "P-NONE",
            name = "无类型单位",
            is_supplier = false,
            is_customer = false,
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var container = await PostRecordAsync(client, token, "md_container_type", new
        {
            code = "PALLET-STD",
            name = "标准托盘",
            kind = "pallet",
            capacity_mode = "barcode_count",
            capacity = 20m,
            allow_nested = false,
            status = 1
        });
        container.GetProperty("code").GetString().Should().Be("PALLET-STD");
    }
}
