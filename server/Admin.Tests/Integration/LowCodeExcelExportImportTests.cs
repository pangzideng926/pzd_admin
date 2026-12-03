using System.Data;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// Wave 3A 通用 Excel (.xlsx) 导出与通用导入（模板、预览、自动映射、映射方案 CRUD、主从分组、partial/rollback、日志与权限）集成测试。
/// </summary>
public sealed class LowCodeExcelExportImportTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededAppFactory()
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
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task DrainLogsAsync()
        {
            var queue = Factory.Services.GetRequiredService<IBackgroundLogQueue>();
            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue("background log queue should drain within timeout");
        }

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static async Task<string> LoginAndGetTokenAsync(
        HttpClient client,
        string tenantCode,
        string account,
        string password)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = "web"
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage Authorized(
        HttpMethod method,
        string url,
        string token,
        object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static HttpRequestMessage AuthorizedMultipart(
        string url,
        string token,
        byte[] fileBytes,
        string fileName,
        string? optionsJson = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(fileBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(
            fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                ? "text/csv"
                : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(fileContent, "file", fileName);
        if (optionsJson is not null)
        {
            content.Add(new StringContent(optionsJson, Encoding.UTF8, "text/plain"), "options");
        }
        req.Content = content;
        return req;
    }

    private static async Task SeedOrderPriorityDictAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            var dictType = new SysDictType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Name = "订单紧急程度",
                Code = "order_priority",
                Status = 1
            };
            await db.Insertable(dictType).ExecuteCommandAsync();
            await db.Insertable(new[]
            {
                new SysDictData { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, DictTypeId = dictType.Id, Label = "普通", Value = "normal", Sort = 1, Status = 1 },
                new SysDictData { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, DictTypeId = dictType.Id, Label = "加急", Value = "urgent", Sort = 2, Status = 1 }
            }).ExecuteCommandAsync();
        }
    }

    private static PageConfig BuildImportOrderConfig(string code = "po_excel", string audit = "confirmAudit") => new()
    {
        Basic = new PageBasicConfig
        {
            Code = code,
            Name = "采购导入单",
            Layout = "masterDetail",
            Audit = audit,
            OpenMode = "drawer"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig
                {
                    Code = "order_no",
                    Label = "订单编号",
                    DataType = "string",
                    Length = 50,
                    Control = "input",
                    Required = true,
                    Unique = true,
                    List = new FieldListConfig { Show = true, Sortable = true, QuickFilter = true }
                },
                new FieldConfig
                {
                    Code = "customer",
                    Label = "客户名称",
                    DataType = "string",
                    Length = 100,
                    Control = "input",
                    Required = true,
                    List = new FieldListConfig { Show = true, QuickFilter = true }
                },
                new FieldConfig
                {
                    Code = "priority",
                    Label = "紧急程度",
                    DataType = "string",
                    Length = 32,
                    Control = "select",
                    Source = new DataSourceRef { Type = "dict", DictCode = "order_priority" },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "channel",
                    Label = "下单渠道",
                    DataType = "string",
                    Length = 32,
                    Control = "select",
                    Source = new DataSourceRef
                    {
                        Type = "options",
                        Options =
                        [
                            new DataSourceOptionItem { Value = JsonDocument.Parse("\"online\"").RootElement, Label = "线上" },
                            new DataSourceOptionItem { Value = JsonDocument.Parse("\"offline\"").RootElement, Label = "线下" }
                        ]
                    },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "tags",
                    Label = "标签",
                    DataType = "text",
                    Control = "multiSelect",
                    Source = new DataSourceRef
                    {
                        Type = "options",
                        Options =
                        [
                            new DataSourceOptionItem { Value = JsonDocument.Parse("\"vip\"").RootElement, Label = "大客户" },
                            new DataSourceOptionItem { Value = JsonDocument.Parse("\"fast\"").RootElement, Label = "极速发货" }
                        ]
                    },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "is_vip",
                    Label = "是否VIP",
                    DataType = "bool",
                    Control = "switch",
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "order_date",
                    Label = "下单日期",
                    DataType = "date",
                    Control = "date",
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "total_amount",
                    Label = "总金额",
                    DataType = "decimal",
                    Precision = 14,
                    Scale = 2,
                    Control = "money",
                    List = new FieldListConfig { Show = true, Summary = "sum" }
                },
                new FieldConfig
                {
                    Code = "secret_note",
                    Label = "内部备注",
                    DataType = "string",
                    Length = 200,
                    Control = "input",
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "readonly_tag",
                    Label = "系统标记",
                    DataType = "string",
                    Length = 50,
                    Control = "input",
                    List = new FieldListConfig { Show = true }
                }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "lines",
                Title = "订单明细",
                AllowAdd = true,
                AllowDelete = true,
                MinRows = 1,
                Fields =
                [
                    new FieldConfig { Code = "sku", Label = "商品编码", DataType = "string", Length = 50, Control = "input", Required = true },
                    new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                    new FieldConfig { Code = "price", Label = "单价", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal", Required = true },
                    new FieldConfig { Code = "line_amount", Label = "行金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }
                ]
            }
        ],
        Rules =
        [
            new PageRuleConfig
            {
                Id = "calc_line_amount",
                Type = "compute",
                Scope = RuleScope.ForDetail("lines"),
                Target = "line_amount",
                Trigger = "change",
                Logic = JsonDocument.Parse("{\"*\": [{\"var\": \"qty\"}, {\"var\": \"price\"}]}").RootElement
            },
            new PageRuleConfig
            {
                Id = "calc_total_amount",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total_amount",
                Trigger = "change",
                Logic = JsonDocument.Parse("{\"sum\": [{\"var\": \"lines.line_amount\"}]}").RootElement
            },
            new PageRuleConfig
            {
                Id = "validate_qty_positive",
                Type = "validate",
                Scope = RuleScope.ForDetail("lines"),
                Target = "qty",
                Trigger = "save",
                Message = "数量必须大于 0",
                Logic = JsonDocument.Parse("{\">\": [{\"var\": \"qty\"}, 0]}").RootElement
            }
        ],
        Actions = new PageActionsConfig
        {
            Builtin = new BuiltinActionsConfig
            {
                Add = true,
                Edit = true,
                Delete = true,
                Import = true,
                Export = true,
                Print = true,
                Confirm = audit == "confirmAudit",
                Audit = audit == "confirmAudit"
            }
        },
        Menu = new PageMenuConfig { ParentId = "0", Sort = 30, Client = "All" }
    };

    private static async Task<long> CreateAndPublishAsync(HttpClient client, string token, PageConfig config)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var pageIdStr = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageIdStr}/publish", token, new
        {
            confirmDestructive = false
        }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return long.Parse(pageIdStr, CultureInfo.InvariantCulture);
    }

    private static byte[] BuildXlsxBytes(Action<DataTable> populate)
    {
        using var table = new DataTable();
        populate(table);
        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, table);
        return ms.ToArray();
    }

    [Fact]
    public async Task ExcelExport_ShouldTranslateLabels_PreserveHeadersWhenEmpty_StripHidden_AndWriteOpLog()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        await SeedOrderPriorityDictAsync(app.Factory.Services);

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var pageId = await CreateAndPublishAsync(client, adminToken, BuildImportOrderConfig("po_xlsx_exp", "confirmAudit"));

        // 配置角色：拥有 export + view，但 secret_note 为 Hidden
        long exporterRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);
                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_xlsx_exp:select" && !m.IsDeleted);
                var exportMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_xlsx_exp:export" && !m.IsDeleted);

                exporterRoleId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new SysRole
                {
                    Id = exporterRoleId,
                    TenantId = tenantId,
                    Name = "Excel导出员",
                    Code = "po_xlsx_exporter",
                    DataScope = DataScopeType.All,
                    Status = 1
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = exporterRoleId, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = exporterRoleId, MenuId = exportMenu.Id }
                }).ExecuteCommandAsync();

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "xlsx_exp_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "导出专员",
                    Status = 1
                };
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = user.Id,
                    RoleId = exporterRoleId
                }).ExecuteCommandAsync();
            }
        }

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken, new
        {
            items = new[]
            {
                new { roleId = exporterRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.secret_note", mode = "Hidden" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var exporterToken = await LoginAndGetTokenAsync(client, "default", "xlsx_exp_user", "Admin@123");

        // 1. 0 行数据时导出 .xlsx 仍应输出表头行（不含 Hidden 列，含单据状态列）
        var emptyRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_xlsx_exp/export", exporterToken, new
        {
            format = "xlsx"
        }));
        emptyRes.StatusCode.Should().Be(HttpStatusCode.OK, await emptyRes.Content.ReadAsStringAsync());
        emptyRes.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        emptyRes.Content.Headers.ContentDisposition!.FileName.Should().EndWith(".xlsx");

        var emptyBytes = await emptyRes.Content.ReadAsByteArrayAsync();
        using (var emptyStream = new MemoryStream(emptyBytes))
        {
            var rows = MiniExcel.Query(emptyStream, useHeaderRow: false).Cast<IDictionary<string, object>>().ToList();
            rows.Should().ContainSingle("0 行数据也应保留表头行");
            var headerValues = rows[0].Values.Select(v => v?.ToString()).ToList();
            headerValues.Should().Contain(["订单编号", "客户名称", "紧急程度", "下单渠道", "标签", "是否VIP", "下单日期", "总金额", "单据状态"]);
            headerValues.Should().NotContain("内部备注");
        }

        // 2. 创建一条单据并导出 .xlsx 验证翻译与格式
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_xlsx_exp", adminToken, new
        {
            order_no = "PO-XLSX-01",
            customer = "测试客户",
            priority = "urgent",
            channel = "online",
            tags = new[] { "vip", "fast" },
            is_vip = true,
            order_date = "2026-05-20",
            secret_note = "TOP_SECRET_TEXT",
            lines = new[]
            {
                new { sku = "A1", qty = 2, price = 150.50m }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());

        var xlsxRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_xlsx_exp/export", exporterToken, new
        {
            format = "xlsx",
            sortBy = "order_no",
            sortDesc = false
        }));
        xlsxRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var xlsxBytes = await xlsxRes.Content.ReadAsByteArrayAsync();

        using (var ms = new MemoryStream(xlsxBytes))
        {
            var dataRows = MiniExcel.Query(ms, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
            dataRows.Should().ContainSingle();
            var row = dataRows[0];
            row["订单编号"]?.ToString().Should().Be("PO-XLSX-01");
            row["紧急程度"]?.ToString().Should().Be("加急");
            row["下单渠道"]?.ToString().Should().Be("线上");
            row["标签"]?.ToString().Should().Be("大客户;极速发货");
            row["是否VIP"]?.ToString().Should().Be("是");
            row["下单日期"]?.ToString().Should().Be("2026-05-20");
            Convert.ToDecimal(row["总金额"], CultureInfo.InvariantCulture).Should().Be(301.00m);
            row["单据状态"]?.ToString().Should().Be("待确认");
            row.ContainsKey("内部备注").Should().BeFalse();
        }

        // 3. 验证 [OpLog] 写入
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var opLogs = await db.Queryable<SysOpLog>()
                    .Where(l => l.Module == "低代码运行时" && l.Action == "导出单据" && l.Url.Contains("po_xlsx_exp"))
                    .ToListAsync();
                opLogs.Should().NotBeEmpty();
            }
        }
    }

    [Fact]
    public async Task ImportTemplate_PreviewAutoMapping_AndMappingCrud_ShouldWork()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        await SeedOrderPriorityDictAsync(app.Factory.Services);

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var pageId = await CreateAndPublishAsync(client, adminToken, BuildImportOrderConfig("po_tpl_map", "none"));

        // 配置只读和隐藏字段以验证模板与预览自动过滤
        long operatorRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);
                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_tpl_map:select" && !m.IsDeleted);
                var importMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_tpl_map:import" && !m.IsDeleted);
                importMenu.Should().NotBeNull("PagePublishService 应根据 BuiltinActionsConfig.Import 生成 lc:{code}:import 按钮权限");

                operatorRoleId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new SysRole
                {
                    Id = operatorRoleId,
                    TenantId = tenantId,
                    Name = "采购导入员",
                    Code = "po_importer",
                    DataScope = DataScopeType.All,
                    Status = 1
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = operatorRoleId, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = operatorRoleId, MenuId = importMenu.Id }
                }).ExecuteCommandAsync();

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "po_imp_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "导入专员",
                    Status = 1
                };
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = user.Id,
                    RoleId = operatorRoleId
                }).ExecuteCommandAsync();
            }
        }

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken, new
        {
            items = new[]
            {
                new { roleId = operatorRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.secret_note", mode = "Hidden" },
                new { roleId = operatorRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.readonly_tag", mode = "ReadOnly" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var importerToken = await LoginAndGetTokenAsync(client, "default", "po_imp_user", "Admin@123");

        // 1. 下载导入模板（含主表 + 第一张明细表，剔除 Hidden / ReadOnly）
        var tplRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/po_tpl_map/import/template", importerToken));
        tplRes.StatusCode.Should().Be(HttpStatusCode.OK, await tplRes.Content.ReadAsStringAsync());
        var tplBytes = await tplRes.Content.ReadAsByteArrayAsync();
        using (var ms = new MemoryStream(tplBytes))
        {
            var rows = MiniExcel.Query(ms, useHeaderRow: false).Cast<IDictionary<string, object>>().ToList();
            rows.Should().ContainSingle();
            var cols = rows[0].Values.Select(v => v?.ToString()).ToList();
            cols.Should().Contain(["订单编号", "客户名称", "商品编码", "数量", "单价"]);
            cols.Should().NotContain(["内部备注", "系统标记"]);
        }

        // 2. 预览 .xlsx（带 * 前缀、前后空格、全空行、包含 Hidden/ReadOnly 列名但不自动映射）
        var previewXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add(" *订单编号 ");
            dt.Columns.Add("客户名称*");
            dt.Columns.Add("内部备注");
            dt.Columns.Add("系统标记");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");
            dt.Rows.Add("PO-100", "微软", "试图篡改隐藏", "试图篡改只读", "SKU-A", "3", "100");
            dt.Rows.Add("", "", "", "", "", "", ""); // 全空行应跳过
            dt.Rows.Add("PO-100", "微软", "试图篡改隐藏", "试图篡改只读", "SKU-B", "2", "50");
        });

        var prevRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_tpl_map/import/preview",
            importerToken,
            previewXlsx,
            "orders.xlsx"));
        prevRes.StatusCode.Should().Be(HttpStatusCode.OK, await prevRes.Content.ReadAsStringAsync());
        var prevData = (await prevRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        prevData.GetProperty("totalRows").GetInt32().Should().Be(2);
        prevData.GetProperty("sampleRows").GetArrayLength().Should().Be(2);

        var headerFieldCodes = prevData.GetProperty("headerFields").EnumerateArray()
            .Select(f => f.GetProperty("code").GetString()!).ToList();
        headerFieldCodes.Should().Contain(["order_no", "customer"]);
        headerFieldCodes.Should().NotContain(["secret_note", "readonly_tag"]);

        var suggested = prevData.GetProperty("suggestedMapping");
        suggested.GetProperty("headerMapping").GetProperty("order_no").GetString().Should().Be("*订单编号");
        suggested.GetProperty("headerMapping").GetProperty("customer").GetString().Should().Be("客户名称*");
        suggested.GetProperty("headerMapping").TryGetProperty("secret_note", out _).Should().BeFalse();
        suggested.GetProperty("headerMapping").TryGetProperty("readonly_tag", out _).Should().BeFalse();
        suggested.GetProperty("detailCode").GetString().Should().Be("lines");
        suggested.GetProperty("detailMapping").GetProperty("sku").GetString().Should().Be("商品编码");
        suggested.GetProperty("groupByColumn").GetString().Should().Be("*订单编号");

        // 3. 预览 .csv（含重名列后缀与全空行跳过）
        var csvBytes = Encoding.UTF8.GetBytes("order_no,customer,customer,sku,qty,price\nPO-C1,客户甲,重复列,SKU-1,1,10\n,,,,,\n");
        var csvPrevRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_tpl_map/import/preview",
            importerToken,
            csvBytes,
            "orders.csv"));
        csvPrevRes.StatusCode.Should().Be(HttpStatusCode.OK, await csvPrevRes.Content.ReadAsStringAsync());
        var csvPrevData = (await csvPrevRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        csvPrevData.GetProperty("totalRows").GetInt32().Should().Be(1);
        csvPrevData.GetProperty("columns").EnumerateArray().Select(x => x.GetString()!).Should().Contain("customer_2");

        // 4. 映射方案 CRUD + 默认标记切换 + 安全拦截 ReadOnly/Hidden
        var badMapRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_tpl_map/import/mappings", importerToken, new
        {
            name = "非法映射",
            headerMapping = new Dictionary<string, string> { ["secret_note"] = "内部备注" }
        }));
        badMapRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var m1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_tpl_map/import/mappings", importerToken, new
        {
            name = "方案一",
            headerMapping = new Dictionary<string, string> { ["order_no"] = "订单编号", ["customer"] = "客户名称" },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string> { ["sku"] = "商品编码", ["qty"] = "数量", ["price"] = "单价" },
            groupByColumn = "订单编号",
            isDefault = true
        }));
        m1Res.StatusCode.Should().Be(HttpStatusCode.OK, await m1Res.Content.ReadAsStringAsync());
        var m1Id = (await m1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var m2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_tpl_map/import/mappings", importerToken, new
        {
            name = "方案二",
            headerMapping = new Dictionary<string, string> { ["order_no"] = "订单编号", ["customer"] = "客户名称" },
            isDefault = true
        }));
        m2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var m2Id = (await m2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/po_tpl_map/import/mappings", importerToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var mappings = (await listRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        mappings.Should().HaveCount(2);
        mappings.Single(x => x.GetProperty("id").GetString() == m1Id).GetProperty("isDefault").GetBoolean().Should().BeFalse();
        mappings.Single(x => x.GetProperty("id").GetString() == m2Id).GetProperty("isDefault").GetBoolean().Should().BeTrue();

        var putRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/po_tpl_map/import/mappings/{m1Id}", importerToken, new
        {
            name = "方案一改",
            headerMapping = new Dictionary<string, string> { ["order_no"] = "订单编号", ["customer"] = "客户名称" },
            isDefault = true
        }));
        putRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await putRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("name").GetString().Should().Be("方案一改");

        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/po_tpl_map/import/mappings/{m2Id}", importerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var afterDel = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/po_tpl_map/import/mappings", importerToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        afterDel.Should().ContainSingle();
    }

    [Fact]
    public async Task ImportExecute_MasterDetailGrouping_ComputeRules_PartialErrorsExcel_Rollback_AndSecurity_ShouldWork()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        await SeedOrderPriorityDictAsync(app.Factory.Services);

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var pageId = await CreateAndPublishAsync(client, adminToken, BuildImportOrderConfig("po_imp_exec", "none"));

        // 准备：viewOnlyUser（仅 view，403）；addOnlyUser（有 add 无 import，应放行）；restrictedImpUser（import + secret_note Hidden + readonly_tag ReadOnly）
        long restrictedRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);

                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_imp_exec:select" && !m.IsDeleted);
                var addMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_imp_exec:create" && !m.IsDeleted);
                var importMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:po_imp_exec:import" && !m.IsDeleted);

                var viewRole = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "仅查看", Code = "po_view_only", DataScope = DataScopeType.All, Status = 1 };
                var addRole = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "仅新增", Code = "po_add_only", DataScope = DataScopeType.All, Status = 1 };
                restrictedRoleId = SnowFlakeSingle.Instance.NextId();
                var restrictedRole = new SysRole { Id = restrictedRoleId, TenantId = tenantId, Name = "受限导入", Code = "po_restricted_imp", DataScope = DataScopeType.All, Status = 1 };

                await db.Insertable(new[] { viewRole, addRole, restrictedRole }).ExecuteCommandAsync();
                await db.Insertable(new[]
                {
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = viewRole.Id, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = addRole.Id, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = addRole.Id, MenuId = addMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = restrictedRole.Id, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = restrictedRole.Id, MenuId = importMenu.Id }
                }).ExecuteCommandAsync();

                var viewUser = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "imp_view_only", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "只看员", Status = 1 };
                var addUser = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "imp_add_only", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "新增员", Status = 1 };
                var restrictedUser = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "imp_restricted", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "受限导入员", Status = 1 };
                await db.Insertable(new[] { viewUser, addUser, restrictedUser }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = viewUser.Id, RoleId = viewRole.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = addUser.Id, RoleId = addRole.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = restrictedUser.Id, RoleId = restrictedRole.Id }
                }).ExecuteCommandAsync();
            }
        }

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken, new
        {
            items = new[]
            {
                new { roleId = restrictedRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.secret_note", mode = "Hidden" },
                new { roleId = restrictedRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.readonly_tag", mode = "ReadOnly" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var viewToken = await LoginAndGetTokenAsync(client, "default", "imp_view_only", "Admin@123");
        var addToken = await LoginAndGetTokenAsync(client, "default", "imp_add_only", "Admin@123");
        var restrictedToken = await LoginAndGetTokenAsync(client, "default", "imp_restricted", "Admin@123");

        // 1. 权限校验：无 import/add 返回 403
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/po_imp_exec/import/template", viewToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var dummyXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("订单编号");
            dt.Columns.Add("客户名称");
            dt.Columns.Add("内部备注");
            dt.Columns.Add("系统标记");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");
            dt.Rows.Add("PO-PERM", "客户", "hack-secret", "hack-ro", "SKU-1", "1", "10");
        });

        (await client.SendAsync(AuthorizedMultipart("/api/v1/lc/po_imp_exec/import/preview", viewToken, dummyXlsx, "perm.xlsx")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. ReadOnly / Hidden 安全校验：映射 Hidden 或 ReadOnly 字段被拒绝，不生效
        var badHiddenExec = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_exec/import/execute",
            restrictedToken,
            dummyXlsx,
            "hack.xlsx",
            JsonSerializer.Serialize(new
            {
                headerMapping = new Dictionary<string, string>
                {
                    ["order_no"] = "订单编号",
                    ["customer"] = "客户名称",
                    ["secret_note"] = "内部备注"
                },
                detailCode = "lines",
                detailMapping = new Dictionary<string, string>
                {
                    ["sku"] = "商品编码",
                    ["qty"] = "数量",
                    ["price"] = "单价"
                },
                groupByColumn = "订单编号",
                mode = "partial"
            })));
        badHiddenExec.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badReadOnlyExec = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_exec/import/execute",
            restrictedToken,
            dummyXlsx,
            "hack2.xlsx",
            JsonSerializer.Serialize(new
            {
                headerMapping = new Dictionary<string, string>
                {
                    ["order_no"] = "订单编号",
                    ["customer"] = "客户名称",
                    ["readonly_tag"] = "系统标记"
                },
                mode = "partial"
            })));
        badReadOnlyExec.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. 主从分组 + 反向标签映射 + 日期 OADate + 计算规则汇总 + partial 部分成功 + 失败 Excel 下载
        // 行 2 & 3：SO-G1（2 条明细：2*100 + 3*50 = 350），dict label "加急" -> "urgent"，options label "线上" -> "online"，multiSelect "大客户;极速发货" -> ["vip","fast"]，bool "是" -> true，Excel OADate 46162 -> 2026-05-20
        // 行 4：SO-G2（qty = -1 触发 validate 规则失败）
        // 行 5：分组列为空 -> 失败
        var oaDate20260520 = new DateTime(2026, 5, 20).ToOADate();
        var partialXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("订单编号");
            dt.Columns.Add("客户名称");
            dt.Columns.Add("紧急程度");
            dt.Columns.Add("下单渠道");
            dt.Columns.Add("标签");
            dt.Columns.Add("是否VIP");
            dt.Columns.Add("下单日期");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");

            dt.Rows.Add("SO-G1", "联想集团", "加急", "线上", "大客户;极速发货", "是", oaDate20260520.ToString(CultureInfo.InvariantCulture), "SKU-01", "2", "100");
            dt.Rows.Add("SO-G1", "联想集团", "加急", "线上", "大客户;极速发货", "是", oaDate20260520.ToString(CultureInfo.InvariantCulture), "SKU-02", "3", "50");
            dt.Rows.Add("SO-G2", "坏订单", "普通", "线下", "大客户", "否", "2026-05-21", "SKU-BAD", "-1", "20");
            dt.Rows.Add("", "缺单号", "普通", "线下", "", "否", "2026-05-21", "SKU-NONE", "1", "10");
        });

        var partialOptions = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["order_no"] = "订单编号",
                ["customer"] = "客户名称",
                ["priority"] = "紧急程度",
                ["channel"] = "下单渠道",
                ["tags"] = "标签",
                ["is_vip"] = "是否VIP",
                ["order_date"] = "下单日期"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["sku"] = "商品编码",
                ["qty"] = "数量",
                ["price"] = "单价"
            },
            groupByColumn = "订单编号",
            mode = "partial",
            saveMappingAs = "标准采购映射"
        });

        // 使用仅拥有 add 权限的用户直接导入（无需单独 lc:{code}:import 权限）
        var partialRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_exec/import/execute",
            addToken,
            partialXlsx,
            "partial_orders.xlsx",
            partialOptions));
        var partialRaw = await partialRes.Content.ReadAsStringAsync();
        partialRes.StatusCode.Should().Be(HttpStatusCode.OK, partialRaw);
        var partialData = JsonDocument.Parse(partialRaw).RootElement.GetProperty("data");
        partialData.GetProperty("status").GetString().Should().Be("Partial", partialRaw);
        partialData.GetProperty("totalRows").GetInt32().Should().Be(4);
        partialData.GetProperty("successRows").GetInt32().Should().Be(2);
        partialData.GetProperty("failedRows").GetInt32().Should().Be(2);
        var partialLogId = partialData.GetProperty("logId").GetString()!;
        partialData.GetProperty("errors").GetArrayLength().Should().Be(2);

        // 验证 SO-G1 主从入库、标签反向映射及汇总计算规则 (2*100 + 3*50 = 350)
        var listPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_imp_exec/page", adminToken, new
        {
            page = 1,
            pageSize = 20
        }));
        listPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await listPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        items.Should().ContainSingle();
        var g1 = items[0];
        g1.GetProperty("order_no").GetString().Should().Be("SO-G1");
        g1.GetProperty("priority").GetString().Should().Be("urgent");
        g1.GetProperty("channel").GetString().Should().Be("online");
        g1.GetProperty("tags").EnumerateArray().Select(x => x.GetString()!).Should().BeEquivalentTo(["vip", "fast"]);
        g1.GetProperty("is_vip").GetBoolean().Should().BeTrue();
        g1.GetProperty("order_date").GetString().Should().Be("2026-05-20");
        g1.GetProperty("total_amount").GetDecimal().Should().Be(350m);
        g1.GetProperty("secret_note").ValueKind.Should().Be(JsonValueKind.Null);
        g1.GetProperty("readonly_tag").ValueKind.Should().Be(JsonValueKind.Null);

        var g1Id = g1.GetProperty("id").GetString()!;
        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_imp_exec/{g1Id}", adminToken));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var lines = (await detailRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("lines").EnumerateArray().ToList();
        lines.Should().HaveCount(2);
        lines[0].GetProperty("line_amount").GetDecimal().Should().Be(200m);
        lines[1].GetProperty("line_amount").GetDecimal().Should().Be(150m);

        // 验证 SaveMappingAs 已自动保存映射方案
        var savedMaps = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/po_imp_exec/import/mappings", addToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        savedMaps.Should().ContainSingle(m => m.GetProperty("name").GetString() == "标准采购映射");

        // 验证导入日志列表、详情与 errors-excel 下载
        var logsRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/po_imp_exec/import/logs?page=1&pageSize=10", addToken));
        logsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await logsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);

        var logDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_imp_exec/import/logs/{partialLogId}", addToken));
        logDetailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var logDetail = (await logDetailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        logDetail.GetProperty("status").GetString().Should().Be("Partial");
        logDetail.GetProperty("errors").GetArrayLength().Should().Be(2);

        var errExcelRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_imp_exec/import/logs/{partialLogId}/errors-excel", addToken));
        errExcelRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var errExcelBytes = await errExcelRes.Content.ReadAsByteArrayAsync();
        using (var errMs = new MemoryStream(errExcelBytes))
        {
            var errRows = MiniExcel.Query(errMs, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
            errRows.Should().HaveCount(2);
            errRows[0].Keys.Should().Contain(["行号", "订单编号", "失败原因"]);
            errRows[0]["失败原因"]?.ToString().Should().Contain("数量必须大于 0");
            errRows[1]["失败原因"]?.ToString().Should().Contain("分组列");
        }

        // 4. 验证 rollback 模式：第 1 组 SO-RB-1 有效并调用 CreateAsync，第 2 组 SO-RB-2 违反业务校验/唯一性 -> 整批 100% 回滚！
        var rollbackXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("订单编号");
            dt.Columns.Add("客户名称");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");
            dt.Rows.Add("SO-RB-1", "回滚测试1", "SKU-1", "2", "100");
            dt.Rows.Add("SO-RB-2", "回滚测试2", "SKU-2", "0", "100"); // qty=0 触发 CreateAsync 内 ValidationException
        });

        var rollbackOptions = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["order_no"] = "订单编号",
                ["customer"] = "客户名称"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["sku"] = "商品编码",
                ["qty"] = "数量",
                ["price"] = "单价"
            },
            groupByColumn = "订单编号",
            mode = "rollback",
            mappingName = "回滚测试方案"
        });

        var rbRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_exec/import/execute",
            restrictedToken,
            rollbackXlsx,
            "rollback_orders.xlsx",
            rollbackOptions));
        rbRes.StatusCode.Should().Be(HttpStatusCode.OK, await rbRes.Content.ReadAsStringAsync());
        var rbData = (await rbRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        rbData.GetProperty("status").GetString().Should().Be("Failed");
        rbData.GetProperty("successRows").GetInt32().Should().Be(0);
        rbData.GetProperty("failedRows").GetInt32().Should().Be(2);
        var rbLogId = rbData.GetProperty("logId").GetString()!;

        // 验证数据库主表与明细表没有任何新增行（依然只有 SO-G1 一笔单据）
        var afterRbPage = (await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_imp_exec/page", adminToken, new
        {
            page = 1,
            pageSize = 20
        }))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterRbPage.GetProperty("total").GetInt32().Should().Be(1, "rollback 失败后 SO-RB-1 必须被整批回滚，0 行新增");

        // 验证 LcImportLog 在事务外仍忠实记录 Failed 日志
        var rbLogDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_imp_exec/import/logs/{rbLogId}", restrictedToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        rbLogDetail.GetProperty("status").GetString().Should().Be("Failed");
        rbLogDetail.GetProperty("mode").GetString().Should().Be("rollback");
        rbLogDetail.GetProperty("successRows").GetInt32().Should().Be(0);
        rbLogDetail.GetProperty("failedRows").GetInt32().Should().Be(2);
        rbLogDetail.GetProperty("errors").GetArrayLength().Should().BeGreaterThan(0);

        // 验证成功导入的单据已在 lc_change_log 中记录为“导入”动作（含单头与明细）
        var importChangeLogsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_imp_exec/{g1Id}/change-logs?page=1&pageSize=10", adminToken));
        importChangeLogsRes.StatusCode.Should().Be(HttpStatusCode.OK, await importChangeLogsRes.Content.ReadAsStringAsync());
        var importBatches = (await importChangeLogsRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        importBatches.Should().ContainSingle(b => b.GetProperty("action").GetString() == "导入");
        var importEntries = importBatches[0].GetProperty("entries").EnumerateArray().ToList();
        importEntries.Should().Contain(e => e.GetProperty("tableCode").GetString() == "header");
        importEntries.Should().Contain(e => e.GetProperty("tableCode").GetString() == "lines");

        // 验证 [OpLog] 写入导入单据操作日志，且 rollback 失败后 lc_change_log 无任何残留记录
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var opLogs = await db.Queryable<SysOpLog>()
                    .Where(l => l.Module == "低代码运行时" && l.Action == "导入单据" && l.Url.Contains("po_imp_exec"))
                    .ToListAsync();
                opLogs.Should().NotBeEmpty();

                var changeLogs = await db.Queryable<Admin.Server.Features.LowCode.Entities.LcChangeLog>()
                    .Where(l => l.PageCode == "po_imp_exec")
                    .ToListAsync();
                changeLogs.Select(c => c.RecordId).Distinct().Should().ContainSingle(id => id == long.Parse(g1Id, CultureInfo.InvariantCulture));
            }
        }
    }

    [Fact]
    public async Task ImportExecute_PartialMode_MasterDetailMixedValidAndInvalidRows_DefaultAndExplicitGroup_ShouldIsolateRowErrors()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        await CreateAndPublishAsync(client, adminToken, BuildImportOrderConfig("po_imp_mix", "none"));

        // 1. 默认分组（未指定 groupByColumn）：含 2 条好行 + 3 条不同类型坏行（格式错 + 两条运行时校验错）
        var defaultGroupXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("订单编号");
            dt.Columns.Add("客户名称");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");

            dt.Rows.Add("PO-MIX-DEF", "客户A", "SKU-GOOD-1", "2", "100");
            dt.Rows.Add("PO-MIX-DEF", "客户A", "SKU-BAD-NEG", "-1", "50");
            dt.Rows.Add("PO-MIX-DEF", "客户A", "SKU-BAD-FMT", "3", "not-a-price");
            dt.Rows.Add("PO-MIX-DEF", "客户A", "SKU-BAD-ZERO", "0", "20");
            dt.Rows.Add("PO-MIX-DEF", "客户A", "SKU-GOOD-2", "4", "25");
        });

        var defaultGroupOptions = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["order_no"] = "订单编号",
                ["customer"] = "客户名称"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["sku"] = "商品编码",
                ["qty"] = "数量",
                ["price"] = "单价"
            },
            mode = "partial"
        });

        var defRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_mix/import/execute",
            adminToken,
            defaultGroupXlsx,
            "default_group_mix.xlsx",
            defaultGroupOptions));
        var defRaw = await defRes.Content.ReadAsStringAsync();
        defRes.StatusCode.Should().Be(HttpStatusCode.OK, defRaw);

        var defData = JsonDocument.Parse(defRaw).RootElement.GetProperty("data");
        defData.GetProperty("status").GetString().Should().Be("Partial", defRaw);
        defData.GetProperty("totalRows").GetInt32().Should().Be(5, defRaw);
        defData.GetProperty("successRows").GetInt32().Should().Be(2, defRaw);
        defData.GetProperty("failedRows").GetInt32().Should().Be(3, defRaw);

        var defErrors = defData.GetProperty("errors").EnumerateArray().ToList();
        defErrors.Should().HaveCount(3, defRaw);
        defErrors.Select(e => e.GetProperty("rowNumber").GetInt32()).Should().ContainInOrder(3, 4, 5);
        defErrors[0].GetProperty("reason").GetString().Should().Contain("数量必须大于 0");
        defErrors[1].GetProperty("reason").GetString().Should().Contain("有效数字");
        defErrors[2].GetProperty("reason").GetString().Should().Contain("数量必须大于 0");

        var listAfterDef = (await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_imp_mix/page", adminToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        listAfterDef.Should().ContainSingle("默认分组应合并 2 条好行创建 1 张单据");
        listAfterDef[0].GetProperty("order_no").GetString().Should().Be("PO-MIX-DEF");
        listAfterDef[0].GetProperty("total_amount").GetDecimal().Should().Be(300m);

        var defDocId = listAfterDef[0].GetProperty("id").GetString()!;
        var defLines = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_imp_mix/{defDocId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("lines").EnumerateArray().ToList();
        defLines.Select(l => l.GetProperty("sku").GetString()!).Should().Equal("SKU-GOOD-1", "SKU-GOOD-2");

        // 2. 显式分组：组 A 全是坏行（2条），组 B 混合 1 坏行 + 2 好行 -> 组 A 不建单但报全部 2 条错，组 B 建 1 单（含 2 好行）并报 1 条错
        var explicitGroupXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("订单编号");
            dt.Columns.Add("客户名称");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");

            dt.Rows.Add("PO-GRP-ALLBAD", "全坏客户", "SKU-AB-1", "-2", "10");
            dt.Rows.Add("PO-GRP-ALLBAD", "全坏客户", "SKU-AB-2", "1", "bad");
            dt.Rows.Add("PO-GRP-MIX", "混合客户", "SKU-MX-BAD", "0", "30");
            dt.Rows.Add("PO-GRP-MIX", "混合客户", "SKU-MX-1", "3", "40");
            dt.Rows.Add("PO-GRP-MIX", "混合客户", "SKU-MX-2", "2", "50");
        });

        var explicitOptions = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["order_no"] = "订单编号",
                ["customer"] = "客户名称"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["sku"] = "商品编码",
                ["qty"] = "数量",
                ["price"] = "单价"
            },
            groupByColumn = "订单编号",
            mode = "partial"
        });

        var expRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_mix/import/execute",
            adminToken,
            explicitGroupXlsx,
            "explicit_group_mix.xlsx",
            explicitOptions));
        var expRaw = await expRes.Content.ReadAsStringAsync();
        expRes.StatusCode.Should().Be(HttpStatusCode.OK, expRaw);

        var expData = JsonDocument.Parse(expRaw).RootElement.GetProperty("data");
        expData.GetProperty("status").GetString().Should().Be("Partial", expRaw);
        expData.GetProperty("totalRows").GetInt32().Should().Be(5, expRaw);
        expData.GetProperty("successRows").GetInt32().Should().Be(2, expRaw);
        expData.GetProperty("failedRows").GetInt32().Should().Be(3, expRaw);
        var expErrors = expData.GetProperty("errors").EnumerateArray().ToList();
        expErrors.Select(e => e.GetProperty("rowNumber").GetInt32()).Should().ContainInOrder(2, 3, 4);

        var listAfterExp = (await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_imp_mix/page", adminToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        listAfterExp.Should().HaveCount(2);
        listAfterExp.Should().NotContain(x => x.GetProperty("order_no").GetString() == "PO-GRP-ALLBAD");
        var mixHdr = listAfterExp.Single(x => x.GetProperty("order_no").GetString() == "PO-GRP-MIX");
        mixHdr.GetProperty("total_amount").GetDecimal().Should().Be(220m);

        // 3. strict / rollback 模式原有整批回滚语义保持不变
        var strictXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("订单编号");
            dt.Columns.Add("客户名称");
            dt.Columns.Add("商品编码");
            dt.Columns.Add("数量");
            dt.Columns.Add("单价");
            dt.Rows.Add("PO-STRICT-1", "严格客户", "SKU-S-1", "5", "10");
            dt.Rows.Add("PO-STRICT-1", "严格客户", "SKU-S-2", "-1", "10");
        });
        var strictOptions = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["order_no"] = "订单编号",
                ["customer"] = "客户名称"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["sku"] = "商品编码",
                ["qty"] = "数量",
                ["price"] = "单价"
            },
            mode = "strict"
        });

        var strictRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/po_imp_mix/import/execute",
            adminToken,
            strictXlsx,
            "strict_mix.xlsx",
            strictOptions));
        strictRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var strictData = JsonDocument.Parse(await strictRes.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        strictData.GetProperty("status").GetString().Should().Be("Failed");
        strictData.GetProperty("successRows").GetInt32().Should().Be(0);
        strictData.GetProperty("failedRows").GetInt32().Should().Be(2);

        var listAfterStrict = (await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_imp_mix/page", adminToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        listAfterStrict.Should().HaveCount(2);
    }
}
