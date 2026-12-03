using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Completion.Services;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Materials;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.Materials.Services;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S7 集成测试：B7-01（完工入库单：FQC 门禁、超产授权、批号/条码生成、倒扣料结算、WIP 平衡与反审核回冲）、
/// B7-02（生产谱系 mes_genealogy 多级正反向追溯）、B7-03（召回影响报告、.xlsx 导出与受影响库存一键冻结）。
/// </summary>
public sealed class MesCompletionAndGenealogyTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class CompletionTestAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public CompletionTestAppFactory()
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
                    services.AddMesCompletionServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            MesWorkOrderSchemaMigrator.InitializeTables(db);
            MesMaterialSchemaMigrator.InitializeTables(db);
            MesCompletionSchemaMigrator.InitializeTables(db);
            await MesWorkOrderSeeder.SeedAsync(db);
            await MesMaterialSeeder.SeedAsync(db);
            await MesCompletionSeeder.SeedAsync(db);
            var synchronizer = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await synchronizer.SyncAsync();
        }

        public Task DisposeAsync()
        {
            Dispose();
            return Task.CompletedTask;
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task SetTenantMesEnabledAsync(bool enabled)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<SysTenant>()
                    .SetColumns(t => t.EnableMes == enabled)
                    .Where(t => t.Code == "default" && !t.IsDeleted)
                    .ExecuteCommandAsync();
            }
        }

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

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = "web"
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("data")
            .GetProperty("accessToken")
            .GetString()!;
    }

    private static long ReadLong(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.Number => element.GetInt64(),
            JsonValueKind.String => long.Parse(element.GetString()!, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unexpected JsonValueKind {element.ValueKind}")
        };

    private static async Task<JsonElement> SendAndUnwrapOkAsync(HttpClient client, HttpRequestMessage req)
    {
        var res = await client.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
    }

    private static async Task<(long TenantId, long OrgId, long AdminId, long UomId, long WhMainId, long LocMainId, long WhLineSideId, long LocLineSideId, long WhFgId, long LocFgId)>
        SeedBaseWarehouseAndUomAsync(CompletionTestAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var tenantId = tenant.Id;
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var orgId = admin.OrgId;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..12],
                Name = "件",
                Precision = 4,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var whMain = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-RM-{Guid.NewGuid():N}"[..12], Name = "原料主仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var whLine = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-LS-{Guid.NewGuid():N}"[..12], Name = "产线边仓", Type = WarehouseTypes.Lineside, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var whFg = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-FG-{Guid.NewGuid():N}"[..12], Name = "成品仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            await db.Insertable(new[] { whMain, whLine, whFg }).ExecuteCommandAsync();

            var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMain.Id, Code = "RM-01", Name = "原料位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLine.Id, Code = "LS-01", Name = "线边位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var locFg = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whFg.Id, Code = "FG-01", Name = "成品位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            await db.Insertable(new[] { locMain, locLine, locFg }).ExecuteCommandAsync();

            return (tenantId, orgId, admin.Id, uom.Id, whMain.Id, locMain.Id, whLine.Id, locLine.Id, whFg.Id, locFg.Id);
        }
    }

    private static MdMaterial CreateMaterial(long tenantId, long orgId, long uomId, string codePrefix, string name, string controlType, string source, long? defaultWhId = null, long? defaultLocId = null, int? shelfLifeDays = null)
        => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            OrgId = orgId,
            Code = $"{codePrefix}-{Guid.NewGuid():N}"[..14],
            Name = name,
            Source = source,
            ControlType = controlType,
            StockUomId = uomId,
            DefaultWarehouseId = defaultWhId,
            DefaultLocationId = defaultLocId,
            ShelfLifeDays = shelfLifeDays,
            InspectMode = MaterialInspectModes.Exempt,
            Status = MasterDataStatus.Enabled,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

    private static async Task<long> InsertBomAndCreateReleasedWoAsync(
        CompletionTestAppFactory app,
        HttpClient client,
        string token,
        long tenantId,
        long orgId,
        long parentMatId,
        long uomId,
        long lineSideWhId,
        decimal planQty,
        params (long MaterialId, decimal UnitQty, string IssueMode)[] children)
    {
        long bomId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var existingBom = await db.Queryable<MdBom>()
                    .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.ParentMaterialId == parentMatId && b.BomVersion == "V1.0")
                    .FirstAsync();

                if (existingBom is not null)
                {
                    bomId = existingBom.Id;
                }
                else
                {
                    var bom = new MdBom
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        OrgId = orgId,
                        ParentMaterialId = parentMatId,
                        BomVersion = "V1.0",
                        DocStatus = MesMasterDocStatus.Audited,
                        IsDefault = true,
                        EffectiveDate = now.AddDays(-1),
                        EffectiveTo = now.AddYears(1),
                        Status = MasterDataStatus.Enabled,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    await db.Insertable(bom).ExecuteCommandAsync();
                    bomId = bom.Id;

                    var lines = children.Select((c, idx) => new MdBomLine
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        OrgId = orgId,
                        HeaderId = bomId,
                        Sort = (idx + 1) * 10,
                        ChildMaterialId = c.MaterialId,
                        UomId = uomId,
                        Qty = c.UnitQty,
                        ScrapRate = 0m,
                        IssueMode = c.IssueMode,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ToList();

                    if (lines.Count > 0)
                    {
                        await db.Insertable(lines).ExecuteCommandAsync();
                    }
                }
            }
        }

        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new CreateWorkOrderRequest
        {
            MaterialId = parentMatId,
            UomId = uomId,
            PlanQty = planQty,
            BomId = bomId,
            LineSideWarehouseId = lineSideWhId,
            ReleaseImmediately = true
        }));

        return ReadLong(woData.GetProperty("id"));
    }

    [Fact]
    public async Task CompletionReceipt_ShouldEnforceFqcGate_AndAllowWhenPassedOrGateDisabled()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-FQC", "FQC门禁成品", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);
        var rmMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-FQC", "原料", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { fgMat, rmMat }).ExecuteCommandAsync();
            }
        }

        var woId = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, fgMat.Id, fx.UomId, fx.WhLineSideId, 10m,
            (rmMat.Id, 1m, BomIssueModes.Pick));

        // 1. 创建并审核生效 FQC 检验方案（且保证 qm.gate.fqc_enabled = true）
        var planRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"FQC-PLAN-{Guid.NewGuid():N}"[..16],
            PlanName = "成品FQC终检方案",
            Stage = QmsStages.Fqc,
            MaterialId = fgMat.Id,
            SamplingMode = "fixed",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            FixedSampleQty = 2m
        }));
        var planId = ReadLong(planRes.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "true"
        }));

        // 2. 创建完工入库单（Qty=4）
        var receipt1 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "FG-LOT-001",
            Qty = 4m
        }));
        var receipt1Id = ReadLong(receipt1.GetProperty("id"));

        // 未传入 FQC 通过结论 -> 422 拦截
        var blockedNoFqc = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receipt1Id}/audit", token, new AuditCompletionReceiptRequest()));
        blockedNoFqc.StatusCode.Should().Be((HttpStatusCode)422, await blockedNoFqc.Content.ReadAsStringAsync());

        // 传入不合格结论 -> 422 拦截
        var blockedFail = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receipt1Id}/audit", token, new AuditCompletionReceiptRequest
        {
            FqcPassed = false,
            FqcConclusion = "unqualified"
        }));
        blockedFail.StatusCode.Should().Be((HttpStatusCode)422, await blockedFail.Content.ReadAsStringAsync());

        // 传入合格结论 -> 放行并入库成功
        var audited1 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receipt1Id}/audit", token, new AuditCompletionReceiptRequest
        {
            FqcPassed = true,
            FqcConclusion = "qualified"
        }));
        audited1.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);

        // 3. 关闭 FQC 门禁开关 -> 不传 FQC 结论直接放行
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "false"
        }));

        var receipt2 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "FG-LOT-002",
            Qty = 6m
        }));
        var receipt2Id = ReadLong(receipt2.GetProperty("id"));

        var audited2 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receipt2Id}/audit", token, new AuditCompletionReceiptRequest()));
        audited2.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
    }

    [Fact]
    public async Task CompletionReceipt_ShouldEnforceOverProduceAuthorization()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-OVR", "超产成品", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);
        var rmMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-OVR", "原料", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);

        long opUserId;
        var opAccount = $"op_{Guid.NewGuid():N}"[..12];
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { fgMat, rmMat }).ExecuteCommandAsync();

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Code = $"comp_op_{Guid.NewGuid():N}"[..16],
                    Name = "完工普通操作员",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();

                var perms = new[]
                {
                    MesCompletionPermissions.CompletionSelect,
                    MesCompletionPermissions.CompletionCreate,
                    MesCompletionPermissions.CompletionAudit,
                    MesWorkOrderPermissions.Select
                };
                var menuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && perms.Contains(m.PermissionCode))
                    .Select(m => m.Id)
                    .ToListAsync();

                var roleMenus = menuIds.Select(mid => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    RoleId = role.Id,
                    MenuId = mid,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(roleMenus).ExecuteCommandAsync();

                var opUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Account = opAccount,
                    Name = "普通完工员",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Op@123456"),
                    Status = 1,
                    IsTenantAdmin = false,
                    IsSuperAdmin = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(opUser).ExecuteCommandAsync();
                opUserId = opUser.Id;

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = opUserId,
                    RoleId = role.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new SysUserWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = opUserId,
                    WarehouseId = fx.WhFgId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        var woId = await InsertBomAndCreateReleasedWoAsync(
            app, client, adminToken, fx.TenantId, fx.OrgId, fgMat.Id, fx.UomId, fx.WhLineSideId, 5m,
            (rmMat.Id, 1m, BomIssueModes.Pick));

        var opToken = await LoginAsync(client, opAccount, "Op@123456");

        var receipt = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", opToken, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "FG-OVR-01",
            Qty = 6m
        }));
        var receiptId = ReadLong(receipt.GetProperty("id"));
        receipt.GetProperty("isOverProduce").GetBoolean().Should().BeTrue();

        // 1. 无超产原因 -> 422
        var noReasonRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptId}/audit", opToken, new AuditCompletionReceiptRequest()));
        noReasonRes.StatusCode.Should().Be((HttpStatusCode)422, await noReasonRes.Content.ReadAsStringAsync());

        // 2. 有原因但操作员无 mes:completion:over_authorize 权限 -> 422
        var noAuthRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptId}/audit", opToken, new AuditCompletionReceiptRequest
        {
            OverProduceReason = "客户追加1件"
        }));
        noAuthRes.StatusCode.Should().Be((HttpStatusCode)422, await noAuthRes.Content.ReadAsStringAsync());

        // 3. 管理员（或具备授权权限人）授权审核 -> 200 通过
        var okRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptId}/audit", adminToken, new AuditCompletionReceiptRequest
        {
            OverProduceReason = "客户加单1件经主管批准"
        }));
        okRes.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        okRes.GetProperty("isOverProduce").GetBoolean().Should().BeTrue();
        okRes.GetProperty("overProduceReason").GetString().Should().Be("客户加单1件经主管批准");
        okRes.GetProperty("workOrderCompletedQty").GetDecimal().Should().Be(6m);
        okRes.GetProperty("workOrderStatus").GetString().Should().Be(MesWorkOrderStatuses.Completed);
    }

    [Fact]
    public async Task CompletionReceipt_AuditAndUnaudit_ShouldHandleBarcodesBackflushWipAndGenealogy()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-BF", "成品(效期+条码)", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId, shelfLifeDays: 180);
        var rmPick = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-PK", "领料子件", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);
        var rmBf = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-BF", "倒扣子件", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhLineSideId, fx.LocLineSideId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { fgMat, rmPick, rmBf }).ExecuteCommandAsync();
            }

            using var _tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
            await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"seed-init-{Guid.NewGuid():N}",
                SourcePage = "opening",
                SourceId = 1,
                SourceNo = "INIT-01",
                Action = "audit",
                Commands =
                [
                    PostingCommand.In(new InventoryDimensionKey(rmPick.Id, fx.WhMainId, fx.LocMainId, "LOT-PK-01"), 50m, InventoryChangeTypes.OpeningInbound),
                    PostingCommand.In(new InventoryDimensionKey(rmBf.Id, fx.WhLineSideId, fx.LocLineSideId, "LOT-BF-01"), 50m, InventoryChangeTypes.OpeningInbound)
                ]
            });
        }

        var woId = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, fgMat.Id, fx.UomId, fx.WhLineSideId, 5m,
            (rmPick.Id, 2m, BomIssueModes.Pick),
            (rmBf.Id, 1m, BomIssueModes.Backflush));

        // 领料 10 件 rmPick
        var issueData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new CreateProdIssueRequest
        {
            WorkOrderId = woId,
            IssueType = MesProdIssueTypes.Issue,
            WarehouseId = fx.WhMainId,
            LineSideWarehouseId = fx.WhLineSideId,
            Lines =
            [
                new SaveProdIssueLineRequest
                {
                    MaterialId = rmPick.Id,
                    WarehouseId = fx.WhMainId,
                    LocationId = fx.LocMainId,
                    LotNo = "LOT-PK-01",
                    Qty = 10m
                }
            ]
        }));
        var issueId = ReadLong(issueData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", token, new AuditProdIssueRequest()));

        // 创建完工入库单（未填 LotNo，启用自动生码，指定生产日期以验证效期透传）
        var produceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var receipt = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            ProduceDate = produceDate,
            Qty = 5m,
            AutoGenerateBarcodes = true
        }));
        var receiptId = ReadLong(receipt.GetProperty("id"));

        // 审核完工入库
        var audited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptId}/audit", token, new AuditCompletionReceiptRequest()));
        audited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        audited.GetProperty("backflushTriggered").GetBoolean().Should().BeTrue();
        audited.GetProperty("workOrderCompletedQty").GetDecimal().Should().Be(5m);
        audited.GetProperty("workOrderStatus").GetString().Should().Be(MesWorkOrderStatuses.Completed);

        var autoLotNo = audited.GetProperty("lotNo").GetString();
        autoLotNo.Should().NotBeNullOrWhiteSpace();
        var genBarcodes = audited.GetProperty("generatedBarcodes");
        genBarcodes.GetArrayLength().Should().BeGreaterThan(0);
        var generatedBcId = ReadLong(genBarcodes[0].GetProperty("barcodeId"));
        var generatedBcCode = genBarcodes[0].GetProperty("code").GetString()!;

        // 校验 WIP 平衡与余额归零
        var wipSummary = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/wip/work-orders/{woId}/summary", token));
        wipSummary.GetProperty("isBalanced").GetBoolean().Should().BeTrue();
        wipSummary.GetProperty("totalWipQty").GetDecimal().Should().Be(0m);

        // 校验库存、条码、倒扣与谱系
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var fgBal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fgMat.Id && b.LotNo == autoLotNo && !b.IsDeleted)
                    .FirstAsync();
                fgBal.Should().NotBeNull();
                fgBal!.OnHand.Should().Be(5m);
                fgBal.ExpireDate.Should().Be(produceDate.AddDays(180));

                var bfBal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == rmBf.Id && b.LotNo == "LOT-BF-01" && !b.IsDeleted)
                    .FirstAsync();
                bfBal!.OnHand.Should().Be(45m);

                var bc = await db.Queryable<BcBarcode>().Where(b => b.Id == generatedBcId).FirstAsync();
                bc!.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);

                var genealogies = await db.Queryable<MesGenealogy>()
                    .Where(g => g.TenantId == fx.TenantId && g.CompletionReceiptId == receiptId && !g.IsDeleted)
                    .ToListAsync();
                genealogies.Should().HaveCount(2);
                genealogies.Should().AllSatisfy(g =>
                {
                    g.IsReversed.Should().BeFalse();
                    g.ParentLotNo.Should().Be(autoLotNo);
                    g.ParentBarcodeCode.Should().Be(generatedBcCode);
                });
                genealogies.Should().Contain(g => g.ChildMaterialId == rmPick.Id && g.ChildLotNo == "LOT-PK-01" && g.ConsumptionType == "issue");
                genealogies.Should().Contain(g => g.ChildMaterialId == rmBf.Id && g.ChildLotNo == "LOT-BF-01" && g.ConsumptionType == "backflush");
            }
        }

        // 反审核完整回冲
        var unaudited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptId}/unaudit", token));
        unaudited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Draft);
        unaudited.GetProperty("backflushTriggered").GetBoolean().Should().BeFalse();
        unaudited.GetProperty("workOrderCompletedQty").GetDecimal().Should().Be(0m);
        unaudited.GetProperty("workOrderStatus").GetString().Should().Be(MesWorkOrderStatuses.InProgress);

        var wipAfterReverse = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/wip/work-orders/{woId}/summary", token));
        wipAfterReverse.GetProperty("isBalanced").GetBoolean().Should().BeTrue();
        wipAfterReverse.GetProperty("totalWipQty").GetDecimal().Should().Be(10m); // 领料10仍在制，倒扣5已回冲

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var fgBal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fgMat.Id && b.LotNo == autoLotNo && !b.IsDeleted)
                    .FirstAsync();
                fgBal!.OnHand.Should().Be(0m);

                var bfBal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == rmBf.Id && b.LotNo == "LOT-BF-01" && !b.IsDeleted)
                    .FirstAsync();
                bfBal!.OnHand.Should().Be(50m);

                var bc = await db.Queryable<BcBarcode>().Where(b => b.Id == generatedBcId).FirstAsync();
                bc!.FlowStatus.Should().Be(BarcodeFlowStatuses.Created);

                var genealogies = await db.Queryable<MesGenealogy>()
                    .Where(g => g.TenantId == fx.TenantId && g.CompletionReceiptId == receiptId && !g.IsDeleted)
                    .ToListAsync();
                genealogies.Should().HaveCount(2);
                genealogies.Should().AllSatisfy(g => g.IsReversed.Should().BeTrue());
            }
        }
    }

    [Fact]
    public async Task Genealogy_MultiLevelForwardBackwardRecallExportAndFreeze_EndToEnd()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var rmRaw = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-RAW", "铜杆原料", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);
        var semiMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "SEMI-M", "半成品线束", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhLineSideId, fx.LocLineSideId);
        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-END", "成品控制器", MaterialControlTypes.Unit, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);

        long supplierId, customerId, purReceiptId;
        var now = DateTime.UtcNow;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { rmRaw, semiMat, fgMat }).ExecuteCommandAsync();

                var supplier = new MdPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Code = $"SUP-{Guid.NewGuid():N}"[..10],
                    Name = "华东铜业供应商",
                    IsSupplier = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var customer = new MdPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Code = $"CUST-{Guid.NewGuid():N}"[..10],
                    Name = "整车大客户Z",
                    IsCustomer = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new[] { supplier, customer }).ExecuteCommandAsync();
                supplierId = supplier.Id;
                customerId = customer.Id;

                // 1. 种子采购入库单 + 库存（原料批次 SUP-LOT-999）
                purReceiptId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsPurReceiptHeader
                {
                    Id = purReceiptId,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    DocNo = $"PR-{Guid.NewGuid():N}"[..14],
                    DocType = PurchaseDocTypes.Receipt,
                    DocStatus = DocStatuses.Audited,
                    PartnerId = supplierId,
                    WarehouseId = fx.WhMainId,
                    ReceiptDate = now.Date,
                    AuditedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsPurReceiptLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = purReceiptId,
                    Sort = 10,
                    MaterialId = rmRaw.Id,
                    UomId = fx.UomId,
                    Qty = 100m,
                    WarehouseId = fx.WhMainId,
                    LocationId = fx.LocMainId,
                    LotNo = "SUP-LOT-999",
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }

            using var _tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
            await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"pur-seed-{purReceiptId}",
                SourcePage = PurchaseDocTypes.Receipt,
                SourceId = purReceiptId,
                SourceNo = "PR-SEED",
                Action = "audit",
                Commands =
                [
                    PostingCommand.In(new InventoryDimensionKey(rmRaw.Id, fx.WhMainId, fx.LocMainId, "SUP-LOT-999"), 100m, InventoryChangeTypes.PurchaseInbound)
                ]
            });
        }

        // 2. 第一级工单：WO-SEMI 领用原料 SUP-LOT-999 (40件) -> 完工入库半成品 SEMI-LOT-888 (20件)
        var woSemiId = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, semiMat.Id, fx.UomId, fx.WhLineSideId, 20m,
            (rmRaw.Id, 2m, BomIssueModes.Pick));

        var semiIssue = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new CreateProdIssueRequest
        {
            WorkOrderId = woSemiId,
            IssueType = MesProdIssueTypes.Issue,
            WarehouseId = fx.WhMainId,
            LineSideWarehouseId = fx.WhLineSideId,
            Lines =
            [
                new SaveProdIssueLineRequest
                {
                    MaterialId = rmRaw.Id,
                    WarehouseId = fx.WhMainId,
                    LocationId = fx.LocMainId,
                    LotNo = "SUP-LOT-999",
                    Qty = 40m
                }
            ]
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{ReadLong(semiIssue.GetProperty("id"))}/audit", token, new AuditProdIssueRequest()));

        var semiCr = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woSemiId,
            WarehouseId = fx.WhLineSideId,
            LocationId = fx.LocLineSideId,
            LotNo = "SEMI-LOT-888",
            Qty = 20m,
            AutoGenerateBarcodes = true
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{ReadLong(semiCr.GetProperty("id"))}/audit", token, new AuditCompletionReceiptRequest()));

        // 3. 第二级工单 A（已完工）：WO-FG-1 领用半成品 SEMI-LOT-888 (10件) -> 完工入库成品 FG-LOT-777 (5件单品条码)
        var woFgId = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, fgMat.Id, fx.UomId, fx.WhLineSideId, 5m,
            (semiMat.Id, 2m, BomIssueModes.Pick));

        var fgIssue = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new CreateProdIssueRequest
        {
            WorkOrderId = woFgId,
            IssueType = MesProdIssueTypes.Issue,
            WarehouseId = fx.WhLineSideId,
            LineSideWarehouseId = fx.WhLineSideId,
            Lines =
            [
                new SaveProdIssueLineRequest
                {
                    MaterialId = semiMat.Id,
                    WarehouseId = fx.WhLineSideId,
                    LocationId = fx.LocLineSideId,
                    LotNo = "SEMI-LOT-888",
                    Qty = 10m
                }
            ]
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{ReadLong(fgIssue.GetProperty("id"))}/audit", token, new AuditProdIssueRequest()));

        var fgCr = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woFgId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "FG-LOT-777",
            Qty = 5m,
            AutoGenerateBarcodes = true
        }));
        var fgCrAudited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{ReadLong(fgCr.GetProperty("id"))}/audit", token, new AuditCompletionReceiptRequest()));
        var fgBarcodes = fgCrAudited.GetProperty("generatedBarcodes");
        fgBarcodes.GetArrayLength().Should().Be(5); // 单品管控物料生成5个单品条码
        var shippedBarcodeId = ReadLong(fgBarcodes[0].GetProperty("barcodeId"));
        var shippedBarcodeCode = fgBarcodes[0].GetProperty("code").GetString()!;
        var remainingBarcodeCode = fgBarcodes[1].GetProperty("code").GetString()!;

        // 4. 第二级工单 B（仍在制未完工）：WO-FG-WIP 领用半成品 SEMI-LOT-888 (4件)
        var woWipId = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, fgMat.Id, fx.UomId, fx.WhLineSideId, 5m,
            (semiMat.Id, 2m, BomIssueModes.Pick));
        var wipIssue = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new CreateProdIssueRequest
        {
            WorkOrderId = woWipId,
            IssueType = MesProdIssueTypes.Issue,
            WarehouseId = fx.WhLineSideId,
            LineSideWarehouseId = fx.WhLineSideId,
            Lines =
            [
                new SaveProdIssueLineRequest
                {
                    MaterialId = semiMat.Id,
                    WarehouseId = fx.WhLineSideId,
                    LocationId = fx.LocLineSideId,
                    LotNo = "SEMI-LOT-888",
                    Qty = 4m
                }
            ]
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{ReadLong(wipIssue.GetProperty("id"))}/audit", token, new AuditProdIssueRequest()));

        // 5. 销售发货出库：将 FG-LOT-777 的 2 件（含 1 个单品条码出库记录）发给客户 CUST-Z，留 3 件在库
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using var _tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
            var delHeaderId = SnowFlakeSingle.Instance.NextId();
            var delLineId = SnowFlakeSingle.Instance.NextId();
            var delDocNo = $"SD-{Guid.NewGuid():N}"[..14];

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new WmsSalDeliveryHeader
                {
                    Id = delHeaderId,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    DocNo = delDocNo,
                    DocType = SalesDocTypes.Delivery,
                    DocStatus = DocStatuses.Audited,
                    PartnerId = customerId,
                    WarehouseId = fx.WhFgId,
                    DeliveryDate = now.Date,
                    AuditedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsSalDeliveryLine
                {
                    Id = delLineId,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = delHeaderId,
                    Sort = 10,
                    MaterialId = fgMat.Id,
                    UomId = fx.UomId,
                    Qty = 2m,
                    WarehouseId = fx.WhFgId,
                    LocationId = fx.LocFgId,
                    LotNo = "FG-LOT-777",
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsSalDeliveryBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = delHeaderId,
                    LineId = delLineId,
                    Sort = 1,
                    BarcodeId = shippedBarcodeId,
                    BarcodeCode = shippedBarcodeCode,
                    MaterialId = fgMat.Id,
                    LotNo = "FG-LOT-777",
                    Qty = 2m,
                    WarehouseId = fx.WhFgId,
                    LocationId = fx.LocFgId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }

            await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"sal-del-{delHeaderId}",
                SourcePage = SalesDocTypes.Delivery,
                SourceId = delHeaderId,
                SourceNo = delDocNo,
                Action = "audit",
                Commands =
                [
                    PostingCommand.Out(
                        new InventoryDimensionKey(fgMat.Id, fx.WhFgId, fx.LocFgId, "FG-LOT-777"),
                        2m,
                        InventoryChangeTypes.SalesOutbound,
                        sourceLineId: delLineId)
                ]
            });
        }

        // 6. 验证正向追溯（从原料批次 SUP-LOT-999 出发，穿透 SEMI -> FG -> 库存/在制/客户发货）
        var fwd = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get,
            $"/api/v1/mes/genealogy/forward?lotNo=SUP-LOT-999&materialId={rmRaw.Id}", token));

        fwd.GetProperty("links").GetArrayLength().Should().BeGreaterThanOrEqualTo(6); // WO-SEMI(1) + WO-FG-1(5 unit barcodes)
        fwd.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("lotNo").GetString()).Should().Contain(["SUP-LOT-999", "SEMI-LOT-888", "FG-LOT-777"]);

        var fwdInStock = fwd.GetProperty("inStockItems").EnumerateArray().ToList();
        fwdInStock.Should().Contain(x => x.GetProperty("lotNo").GetString() == "SUP-LOT-999" && x.GetProperty("onHand").GetDecimal() == 60m);
        fwdInStock.Should().Contain(x => x.GetProperty("lotNo").GetString() == "SEMI-LOT-888" && x.GetProperty("onHand").GetDecimal() == 6m);
        fwdInStock.Should().Contain(x => x.GetProperty("lotNo").GetString() == "FG-LOT-777" && x.GetProperty("onHand").GetDecimal() == 3m);

        var fwdWip = fwd.GetProperty("wipWorkOrders").EnumerateArray().ToList();
        fwdWip.Should().ContainSingle(x => ReadLong(x.GetProperty("workOrderId")) == woWipId && x.GetProperty("wipQty").GetDecimal() == 4m);

        var fwdShipped = fwd.GetProperty("shippedDeliveries").EnumerateArray().ToList();
        fwdShipped.Should().ContainSingle(x =>
            x.GetProperty("partnerName").GetString() == "整车大客户Z"
            && x.GetProperty("lotNo").GetString() == "FG-LOT-777"
            && x.GetProperty("barcodeCode").GetString() == shippedBarcodeCode
            && x.GetProperty("qty").GetDecimal() == 2m);

        // 7. 验证反向追溯（从在库成品单品条码出发 -> 溯源至 SEMI-LOT-888 -> SUP-LOT-999 -> 供应商 华东铜业供应商）
        var bwd = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get,
            $"/api/v1/mes/genealogy/backward?barcodeCode={Uri.EscapeDataString(remainingBarcodeCode)}", token));

        bwd.GetProperty("links").EnumerateArray().Should().Contain(l => l.GetProperty("childLotNo").GetString() == "SEMI-LOT-888");
        bwd.GetProperty("links").EnumerateArray().Should().Contain(l => l.GetProperty("childLotNo").GetString() == "SUP-LOT-999");
        var purSources = bwd.GetProperty("purchaseSources").EnumerateArray().ToList();
        purSources.Should().ContainSingle(s =>
            s.GetProperty("supplierName").GetString() == "华东铜业供应商"
            && s.GetProperty("lotNo").GetString() == "SUP-LOT-999");

        // 8. 验证召回报告与 .xlsx 导出
        var report = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get,
            $"/api/v1/mes/genealogy/recall-report?lotNo=SUP-LOT-999&materialId={rmRaw.Id}", token));
        report.GetProperty("totalInStockAvailable").GetDecimal().Should().Be(69m); // 60 + 6 + 3
        report.GetProperty("totalWipQty").GetDecimal().Should().Be(4m);
        report.GetProperty("totalShippedQty").GetDecimal().Should().Be(2m);

        var exportRes = await client.SendAsync(Authorized(HttpMethod.Get,
            $"/api/v1/mes/genealogy/recall-report/export?lotNo=SUP-LOT-999&materialId={rmRaw.Id}", token));
        exportRes.StatusCode.Should().Be(HttpStatusCode.OK);
        exportRes.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var excelBytes = await exportRes.Content.ReadAsByteArrayAsync();
        excelBytes.Length.Should().BeGreaterThan(500);

        using (var ms = new MemoryStream(excelBytes))
        {
            var sheetNames = MiniExcel.GetSheetNames(ms);
            sheetNames.Should().Contain(["受影响在库库存", "受影响在制工单", "受影响已发货清单"]);
            ms.Position = 0;
            var stockRows = MiniExcel.Query(ms, sheetName: "受影响在库库存", useHeaderRow: true).ToList();
            stockRows.Count.Should().Be(3);
            ms.Position = 0;
            var wipRows = MiniExcel.Query(ms, sheetName: "受影响在制工单", useHeaderRow: true).ToList();
            wipRows.Count.Should().Be(1);
            ms.Position = 0;
            var shippedRows = MiniExcel.Query(ms, sheetName: "受影响已发货清单", useHeaderRow: true).ToList();
            shippedRows.Count.Should().Be(1);
        }

        // 9. 验证受影响库存一键冻结 & InvBalance.Locked 增加 & 幂等重放
        var freezeRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/genealogy/recall-freeze", token, new RecallFreezeRequest
        {
            MaterialId = rmRaw.Id,
            LotNo = "SUP-LOT-999",
            Reason = "铜杆原料重金属超标召回冻结"
        }));
        freezeRes.GetProperty("frozenCount").GetInt32().Should().Be(3);
        freezeRes.GetProperty("totalFrozenQty").GetDecimal().Should().Be(69m);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bals = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && !b.IsDeleted && new[] { "SUP-LOT-999", "SEMI-LOT-888", "FG-LOT-777" }.Contains(b.LotNo))
                    .ToListAsync();
                bals.Should().HaveCount(3);
                bals.Should().AllSatisfy(b =>
                {
                    b.Locked.Should().Be(b.OnHand);
                    b.Available.Should().Be(0m);
                });

                var locks = await db.Queryable<InvLock>()
                    .Where(l => l.TenantId == fx.TenantId && !l.IsDeleted && l.Reason == InventoryLockReasons.QcUnqualified)
                    .ToListAsync();
                locks.Sum(l => l.Qty).Should().Be(69m);
            }
        }

        // 再次调用一键冻结 -> 幂等返回 0 新冻结（不报错）
        var freezeSecond = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/genealogy/recall-freeze", token, new RecallFreezeRequest
        {
            MaterialId = rmRaw.Id,
            LotNo = "SUP-LOT-999"
        }));
        freezeSecond.GetProperty("frozenCount").GetInt32().Should().Be(0);
        freezeSecond.GetProperty("totalFrozenQty").GetDecimal().Should().Be(0m);
        freezeSecond.GetProperty("alreadyLockedQty").GetDecimal().Should().Be(69m);
    }

    [Fact]
    public async Task TenantMesDisabled_ShouldReturn403ForAllCompletionAndGenealogyEndpoints_AndHideMenus()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(false);

        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 菜单裁剪检查：enable_mes = false 时隐藏 /mes/completions 与 /mes/genealogy
        var meOff = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/auth/me", token));
        var menusOffJson = meOff.GetProperty("menus").GetRawText();
        menusOffJson.Should().NotContain("/mes/completions");
        menusOffJson.Should().NotContain("/mes/genealogy");

        // 2. 全接口返回 403
        var endpoints = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/mes/completions", null),
            (HttpMethod.Get, "/api/v1/mes/completions/1", null),
            (HttpMethod.Post, "/api/v1/mes/completions", new CreateCompletionReceiptRequest { WorkOrderId = 1, WarehouseId = 1, Qty = 1m }),
            (HttpMethod.Put, "/api/v1/mes/completions/1", new UpdateCompletionReceiptRequest { WarehouseId = 1, Qty = 1m }),
            (HttpMethod.Delete, "/api/v1/mes/completions/1", null),
            (HttpMethod.Post, "/api/v1/mes/completions/1/audit", new AuditCompletionReceiptRequest()),
            (HttpMethod.Post, "/api/v1/mes/completions/1/unaudit", null),
            (HttpMethod.Post, "/api/v1/mes/completions/1/cancel", null),
            (HttpMethod.Get, "/api/v1/mes/genealogy/forward?lotNo=L1", null),
            (HttpMethod.Get, "/api/v1/mes/genealogy/backward?lotNo=L1", null),
            (HttpMethod.Get, "/api/v1/mes/genealogy/recall-report?lotNo=L1", null),
            (HttpMethod.Get, "/api/v1/mes/genealogy/recall-report/export?lotNo=L1", null),
            (HttpMethod.Post, "/api/v1/mes/genealogy/recall-freeze", new RecallFreezeRequest { LotNo = "L1" })
        };

        foreach (var (method, url, body) in endpoints)
        {
            var res = await client.SendAsync(Authorized(method, url, token, body));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {url} should be 403 when enable_mes=false");
        }

        // 3. 开启 MES 后菜单恢复显示
        await app.SetTenantMesEnabledAsync(true);
        var meOn = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/auth/me", token));
        var menusOnJson = meOn.GetProperty("menus").GetRawText();
        menusOnJson.Should().Contain("/mes/completions");
        menusOnJson.Should().Contain("/mes/genealogy");
    }

    [Fact]
    public async Task CompletionReceipt_WhenFinalOperationReportedPartialGood_ShouldCapNormalQtyAtGoodQtyAndBlockUnauthorizedOverProduce()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-CAP", "报工上限成品", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);
        var rmMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-CAP", "原料", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);

        long op1Id, op2Id, wcId, opUserId;
        var opAccount = $"op_cap_{Guid.NewGuid():N}"[..12];

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { fgMat, rmMat }).ExecuteCommandAsync();

                var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, OrgId = fx.OrgId, Code = $"OP1-{Guid.NewGuid():N}"[..10], Name = "前序", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var op2 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, OrgId = fx.OrgId, Code = $"OP2-{Guid.NewGuid():N}"[..10], Name = "末序", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var wc = new MesWorkCenter { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, OrgId = fx.OrgId, Code = $"WC-CAP-{Guid.NewGuid():N}"[..12], Name = "测试产线", CenterType = WorkCenterTypes.Line, WarehouseId = fx.WhLineSideId, LocationId = fx.LocLineSideId, DailyCapacityHours = 16m, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { op1, op2 }).ExecuteCommandAsync();
                await db.Insertable(wc).ExecuteCommandAsync();
                op1Id = op1.Id;
                op2Id = op2.Id;
                wcId = wc.Id;

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Code = $"comp_cap_{Guid.NewGuid():N}"[..16],
                    Name = "普通完工入库员",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();

                var perms = new[]
                {
                    MesCompletionPermissions.CompletionSelect,
                    MesCompletionPermissions.CompletionCreate,
                    MesCompletionPermissions.CompletionAudit,
                    MesWorkOrderPermissions.Select
                };
                var menuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && perms.Contains(m.PermissionCode))
                    .Select(m => m.Id)
                    .ToListAsync();

                await db.Insertable(menuIds.Select(mid => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    RoleId = role.Id,
                    MenuId = mid,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()).ExecuteCommandAsync();

                var opUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Account = opAccount,
                    Name = "普通完工员",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Op@123456"),
                    Status = 1,
                    IsTenantAdmin = false,
                    IsSuperAdmin = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(opUser).ExecuteCommandAsync();
                opUserId = opUser.Id;

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = opUserId,
                    RoleId = role.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new SysUserWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = opUserId,
                    WarehouseId = fx.WhFgId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        // 关闭 FQC 门禁以专注测试报工良品上限与超产拦截
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", adminToken, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "false"
        }));

        // 创建并审核工艺路线（Op10 -> Op20）
        var rtData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", adminToken, new
        {
            code = $"RT-CAP-{Guid.NewGuid():N}"[..14],
            name = "两道工序路线",
            material_id = fgMat.Id.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = wcId.ToString(CultureInfo.InvariantCulture), successor_step_seq = 20, is_report = true, is_inspect = false },
                new { seq = 20, operation_id = op2Id.ToString(CultureInfo.InvariantCulture), work_center_id = wcId.ToString(CultureInfo.InvariantCulture), predecessor_step_seq = 10, is_report = true, is_inspect = false }
            }
        }));
        var routingId = ReadLong(rtData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", adminToken));

        // 创建并下达计划 10 的工单
        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", adminToken, new CreateWorkOrderRequest
        {
            MaterialId = fgMat.Id,
            UomId = fx.UomId,
            PlanQty = 10m,
            RoutingId = routingId,
            WorkCenterId = wcId,
            LineSideWarehouseId = fx.WhLineSideId,
            ReleaseImmediately = true
        }));
        var woId = ReadLong(woData.GetProperty("id"));
        var op10Id = ReadLong(woData.GetProperty("operations")[0].GetProperty("id"));
        var op20Id = ReadLong(woData.GetProperty("operations")[1].GetProperty("id"));

        // 工序 10 开工并报工良品 10
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", adminToken, new { workOrderId = woId, woOperationId = op10Id, startQty = 10m }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", adminToken, new { workOrderId = woId, woOperationId = op10Id, goodQty = 10m, ngQty = 0m, scrapQty = 0m, workMinutes = 20m }));

        // 工序 20 开工并报工 良 8 / 不良 1 / 报废 1（末序 GoodQty = 8）
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", adminToken, new { workOrderId = woId, woOperationId = op20Id, startQty = 10m }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", adminToken, new { workOrderId = woId, woOperationId = op20Id, goodQty = 8m, ngQty = 1m, scrapQty = 1m, workMinutes = 20m }));

        var opToken = await LoginAsync(client, opAccount, "Op@123456");

        // 首张完工入库单 Qty = 8（未超末序良品 8）-> 正常通过
        var cr1 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", opToken, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "FG-CAP-01",
            Qty = 8m
        }));
        cr1.GetProperty("isOverProduce").GetBoolean().Should().BeFalse();
        var cr1Id = ReadLong(cr1.GetProperty("id"));
        var cr1Audited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/audit", opToken, new AuditCompletionReceiptRequest()));
        cr1Audited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);

        // 第二张完工入库单 Qty = 1（累计 8 + 1 = 9 > 末序良品 8，即使未超计划 10 也视为超产）
        var cr2 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", opToken, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "FG-CAP-02",
            Qty = 1m
        }));
        cr2.GetProperty("isOverProduce").GetBoolean().Should().BeTrue();
        var cr2Id = ReadLong(cr2.GetProperty("id"));

        // 即使是管理员未填写超产原因也不允许审核通过 -> 422
        var adminNoReasonRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", adminToken, new AuditCompletionReceiptRequest()));
        adminNoReasonRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await adminNoReasonRes.Content.ReadAsStringAsync());

        // 有超产原因但操作员无授权权限 -> 422
        var opWithReasonRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", opToken, new AuditCompletionReceiptRequest
        {
            OverProduceReason = "返工复检合格多出1件"
        }));
        opWithReasonRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await opWithReasonRes.Content.ReadAsStringAsync());

        // 有超产原因且管理员授权审核 -> 200 OK
        var okRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", adminToken, new AuditCompletionReceiptRequest
        {
            OverProduceReason = "返工复检合格多出1件并获主管批准"
        }));
        okRes.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        okRes.GetProperty("isOverProduce").GetBoolean().Should().BeTrue();
        okRes.GetProperty("workOrderCompletedQty").GetDecimal().Should().Be(9m);
    }

    [Fact]
    public async Task CompletionReceipt_FqcLotMismatch_ShouldBlockBothExplicitAndAutoLookup_AndPassWhenLotMatches()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-LOTCHK", "FQC批号一致性成品", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);
        var rmMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-LOTCHK", "原料", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { fgMat, rmMat }).ExecuteCommandAsync();
            }
        }

        var woId = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, fgMat.Id, fx.UomId, fx.WhLineSideId, 10m,
            (rmMat.Id, 1m, BomIssueModes.Pick));

        // 创建并审核生效 FQC 检验方案（开启 qm.gate.fqc_enabled = true）
        var planRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"FQC-LOT-{Guid.NewGuid():N}"[..16],
            PlanName = "成品FQC批号检验方案",
            Stage = QmsStages.Fqc,
            MaterialId = fgMat.Id,
            SamplingMode = "fixed",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            FixedSampleQty = 2m
        }));
        var planId = ReadLong(planRes.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "true"
        }));

        // 1. 对工单创建 FQC 检验单（批号 QA-FG-LOT-003）并判定合格
        var fqcCreated = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = woId,
            LotNo = "QA-FG-LOT-003",
            LotQty = 10m
        }));
        var fqcId = ReadLong(fqcCreated.GetProperty("id"));
        var fqcInspectNo = fqcCreated.GetProperty("inspectNo").GetString()!;

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqcId}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = 2m,
            UnqualifiedQty = 0m
        }));

        // 2. 用批号 003B 建完工入库单（显式带该 fqcInspectionId）-> 审核必须 422 拦截
        var receiptExplicit = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "003B",
            Qty = 4m,
            FqcInspectionId = fqcId
        }));
        var receiptExplicitId = ReadLong(receiptExplicit.GetProperty("id"));

        var blockedExplicit = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptExplicitId}/audit", token, new AuditCompletionReceiptRequest()));
        var blockedExplicitBody = await blockedExplicit.Content.ReadAsStringAsync();
        blockedExplicit.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedExplicitBody);
        blockedExplicitBody.Should().Contain(fqcInspectNo);
        blockedExplicitBody.Should().Contain("QA-FG-LOT-003");
        blockedExplicitBody.Should().Contain("003B");

        // 即使审核请求同时传 FqcPassed=true / FqcConclusion="qualified" 防绕过，也必须被 422 拦截
        var blockedBypass = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptExplicitId}/audit", token, new AuditCompletionReceiptRequest
        {
            FqcInspectionId = fqcId,
            FqcPassed = true,
            FqcConclusion = "qualified"
        }));
        blockedBypass.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedBypass.Content.ReadAsStringAsync());

        // 3. 用批号 003B 建完工入库单（不带 fqcInspectionId，走自动查找）-> 审核同样必须 422 拦截
        var receiptAuto = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = woId,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "003B",
            Qty = 3m
        }));
        var receiptAutoId = ReadLong(receiptAuto.GetProperty("id"));

        var blockedAuto = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptAutoId}/audit", token, new AuditCompletionReceiptRequest()));
        blockedAuto.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedAuto.Content.ReadAsStringAsync());

        // 4. 兜底检查：即使关闭 FQC 门禁开关，显式引用了批号不一致的 fqcInspectionId 仍必须 422 拦截
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "false"
        }));

        var blockedEvenGateOff = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptExplicitId}/audit", token, new AuditCompletionReceiptRequest()));
        blockedEvenGateOff.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedEvenGateOff.Content.ReadAsStringAsync());

        // 重新开启门禁
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "true"
        }));

        // 5. 改为同批号 QA-FG-LOT-003（含大小写/空白归一化验证）-> 显式携带与自动查找均 200 通过
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/mes/completions/{receiptExplicitId}", token, new UpdateCompletionReceiptRequest
        {
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = " qa-fg-lot-003 ",
            Qty = 4m,
            FqcInspectionId = fqcId
        }));

        var auditedExplicit = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptExplicitId}/audit", token, new AuditCompletionReceiptRequest()));
        auditedExplicit.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        ReadLong(auditedExplicit.GetProperty("fqcInspectionId")).Should().Be(fqcId);

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/mes/completions/{receiptAutoId}", token, new UpdateCompletionReceiptRequest
        {
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-003",
            Qty = 3m
        }));

        var auditedAuto = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{receiptAutoId}/audit", token, new AuditCompletionReceiptRequest()));
        auditedAuto.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        ReadLong(auditedAuto.GetProperty("fqcInspectionId")).Should().Be(fqcId);
    }

    [Fact]
    public async Task CompletionReceipt_FqcPassedQtyQuota_ShouldBlockSingleAndCumulativeExceed_AndReleaseOnUnaudit()
    {
        using var app = new CompletionTestAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);

        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedBaseWarehouseAndUomAsync(app);

        var fgMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-QUOTA", "FQC额度成品", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);
        var fgSampleMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "FG-SMPL", "FQC抽样成品", MaterialControlTypes.Lot, MaterialSources.SelfMade, fx.WhFgId, fx.LocFgId);
        var rmMat = CreateMaterial(fx.TenantId, fx.OrgId, fx.UomId, "RM-QUOTA", "原料", MaterialControlTypes.Lot, MaterialSources.Purchase, fx.WhMainId, fx.LocMainId);

        long op1Id, wcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[] { fgMat, fgSampleMat, rmMat }).ExecuteCommandAsync();

                var op1 = new MdOperation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Code = $"OP-Q-{Guid.NewGuid():N}"[..12],
                    Name = "终检前工序",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var wc = new MesWorkCenter
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Code = $"WC-Q-{Guid.NewGuid():N}"[..12],
                    Name = "额度测试线",
                    CenterType = WorkCenterTypes.Line,
                    WarehouseId = fx.WhLineSideId,
                    LocationId = fx.LocLineSideId,
                    DailyCapacityHours = 16m,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(op1).ExecuteCommandAsync();
                await db.Insertable(wc).ExecuteCommandAsync();
                op1Id = op1.Id;
                wcId = wc.Id;
            }
        }

        // 开启 FQC 门禁参数
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateFqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0,
            value = "true"
        }));

        // 创建并审核主工艺路线
        var rt1 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-Q1-{Guid.NewGuid():N}"[..14],
            name = "FQC额度测试工艺1",
            material_id = fgMat.Id.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = wcId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "none", is_report = true, is_inspect = false }
            }
        }));
        var routing1Id = ReadLong(rt1.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routing1Id}/audit", token));

        // 方案1：固定抽样 5 件（LotQty=5 时全检 SampleQty=5）
        var plan1Res = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"FQC-Q5-{Guid.NewGuid():N}"[..16],
            PlanName = "FQC全检额度方案",
            Stage = QmsStages.Fqc,
            MaterialId = fgMat.Id,
            SamplingMode = "fixed",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            FixedSampleQty = 5m
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{ReadLong(plan1Res.GetProperty("id"))}/audit", token));

        // 创建工单1（PlanQty = 10），报工良品 10（满足工单良品上限 10，专注测试 FQC 合格量 5 拦截）
        var wo1Res = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new CreateWorkOrderRequest
        {
            MaterialId = fgMat.Id,
            UomId = fx.UomId,
            PlanQty = 10m,
            RoutingId = routing1Id,
            WorkCenterId = wcId,
            LineSideWarehouseId = fx.WhLineSideId,
            ReleaseImmediately = true
        }));
        var wo1Id = ReadLong(wo1Res.GetProperty("id"));
        var wo1Op10Id = ReadLong(wo1Res.GetProperty("operations")[0].GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new { workOrderId = wo1Id, woOperationId = wo1Op10Id, startQty = 10m }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new { workOrderId = wo1Id, woOperationId = wo1Op10Id, goodQty = 10m, ngQty = 0m, scrapQty = 0m, workMinutes = 10m }));

        // 创建 FQC1（LotNo = QA-FG-LOT-006, LotQty = 5）并判定合格 5
        var fqc1Res = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = wo1Id,
            LotNo = "QA-FG-LOT-006",
            LotQty = 5m
        }));
        var fqc1Id = ReadLong(fqc1Res.GetProperty("id"));
        var fqc1InspectNo = fqc1Res.GetProperty("inspectNo").GetString()!;
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqc1Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = 5m,
            UnqualifiedQty = 0m
        }));

        // 1. 单张超额：CR Qty = 6 > FQC1 合格量 5（尽管 <= 工单良品 10）-> 422 拦截
        var cr1 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo1Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-006",
            Qty = 6m,
            FqcInspectionId = fqc1Id
        }));
        var cr1Id = ReadLong(cr1.GetProperty("id"));

        var blockedSingle = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/audit", token, new AuditCompletionReceiptRequest()));
        var blockedSingleBody = await blockedSingle.Content.ReadAsStringAsync();
        blockedSingle.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedSingleBody);
        blockedSingleBody.Should().Contain(fqc1InspectNo);

        var blockedSingleBypass = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/audit", token, new AuditCompletionReceiptRequest
        {
            FqcInspectionId = fqc1Id,
            FqcPassed = true,
            FqcConclusion = "qualified"
        }));
        blockedSingleBypass.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedSingleBypass.Content.ReadAsStringAsync());

        // 2. 改为 Qty = 4 -> 200 通过；再建 CR2 Qty = 2（累计 4 + 2 = 6 > 5）-> 显式与自动查找均 422 拦截
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/mes/completions/{cr1Id}", token, new UpdateCompletionReceiptRequest
        {
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-006",
            Qty = 4m,
            FqcInspectionId = fqc1Id
        }));
        var cr1Audited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/audit", token, new AuditCompletionReceiptRequest()));
        cr1Audited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);

        var cr2 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo1Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-006",
            Qty = 2m
        }));
        var cr2Id = ReadLong(cr2.GetProperty("id"));

        var blockedCumExplicit = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", token, new AuditCompletionReceiptRequest
        {
            FqcInspectionId = fqc1Id
        }));
        blockedCumExplicit.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedCumExplicit.Content.ReadAsStringAsync());

        var blockedCumAuto = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", token, new AuditCompletionReceiptRequest()));
        blockedCumAuto.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedCumAuto.Content.ReadAsStringAsync());

        var blockedCumAutoBypass = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", token, new AuditCompletionReceiptRequest
        {
            FqcPassed = true,
            FqcConclusion = "qualified"
        }));
        blockedCumAutoBypass.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedCumAutoBypass.Content.ReadAsStringAsync());

        // 改为 Qty = 1（累计 4 + 1 = 5 <= 5）-> 200 通过并绑定 fqc1Id
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/mes/completions/{cr2Id}", token, new UpdateCompletionReceiptRequest
        {
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-006",
            Qty = 1m
        }));
        var cr2Audited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", token, new AuditCompletionReceiptRequest()));
        cr2Audited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        ReadLong(cr2Audited.GetProperty("fqcInspectionId")).Should().Be(fqc1Id);

        // 3. 反审核 CR1（释放 4 件占用）-> 新建 CR3（Qty = 4）审核通过（累计 1 + 4 = 5 <= 5）
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/unaudit", token));

        var cr3 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo1Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-006",
            Qty = 4m
        }));
        var cr3Id = ReadLong(cr3.GetProperty("id"));
        var cr3Audited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr3Id}/audit", token, new AuditCompletionReceiptRequest()));
        cr3Audited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        ReadLong(cr3Audited.GetProperty("fqcInspectionId")).Should().Be(fqc1Id);

        // 4. 同批补做 FQC2（LotQty = 5, pass, QualifiedQty = 5）-> 新入库单 Qty = 5 不传 FqcInspectionId 自动切换绑定 fqc2Id
        var fqc2Res = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = wo1Id,
            LotNo = "QA-FG-LOT-006",
            LotQty = 5m
        }));
        var fqc2Id = ReadLong(fqc2Res.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqc2Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = 5m,
            UnqualifiedQty = 0m
        }));

        var cr4 = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo1Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "QA-FG-LOT-006",
            Qty = 5m
        }));
        var cr4Audited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{ReadLong(cr4.GetProperty("id"))}/audit", token, new AuditCompletionReceiptRequest()));
        cr4Audited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        ReadLong(cr4Audited.GetProperty("fqcInspectionId")).Should().Be(fqc2Id);

        // 5. 抽样放行整批口径 vs 显式部分合格口径（固定抽样 2 件）
        var plan2Res = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"FQC-Q2-{Guid.NewGuid():N}"[..16],
            PlanName = "FQC固定抽样2件方案",
            Stage = QmsStages.Fqc,
            MaterialId = fgSampleMat.Id,
            SamplingMode = "fixed",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            FixedSampleQty = 2m
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{ReadLong(plan2Res.GetProperty("id"))}/audit", token));

        var wo2Id = await InsertBomAndCreateReleasedWoAsync(
            app, client, token, fx.TenantId, fx.OrgId, fgSampleMat.Id, fx.UomId, fx.WhLineSideId, 10m,
            (rmMat.Id, 1m, BomIssueModes.Pick));

        // 5a. 抽样合格（LotQty=5, SampleQty=2, QualifiedQty=2, UnqualifiedQty=0）-> 整批放行 5 件；超出则拦截
        var fqcSampleRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = wo2Id,
            LotNo = "LOT-SAMPLE",
            LotQty = 5m
        }));
        var fqcSampleId = ReadLong(fqcSampleRes.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqcSampleId}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = 2m,
            UnqualifiedQty = 0m
        }));

        var crSampleOk = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo2Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "LOT-SAMPLE",
            Qty = 5m,
            FqcInspectionId = fqcSampleId
        }));
        (await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{ReadLong(crSampleOk.GetProperty("id"))}/audit", token, new AuditCompletionReceiptRequest())))
            .GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);

        var crSampleOver = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo2Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "LOT-SAMPLE",
            Qty = 1m,
            FqcInspectionId = fqcSampleId
        }));
        var blockedSampleOver = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{ReadLong(crSampleOver.GetProperty("id"))}/audit", token, new AuditCompletionReceiptRequest()));
        blockedSampleOver.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedSampleOver.Content.ReadAsStringAsync());

        // 5b. 全检部分合格（LotQty=5, SampleQty=2, QualifiedQty=3, UnqualifiedQty=2）-> 仅允许入库 3 件
        var fqcPartialRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = wo2Id,
            LotNo = "LOT-PARTIAL",
            LotQty = 5m
        }));
        var fqcPartialId = ReadLong(fqcPartialRes.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqcPartialId}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = 3m,
            UnqualifiedQty = 2m
        }));

        var crPartial = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new CreateCompletionReceiptRequest
        {
            WorkOrderId = wo2Id,
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "LOT-PARTIAL",
            Qty = 4m,
            FqcInspectionId = fqcPartialId
        }));
        var crPartialId = ReadLong(crPartial.GetProperty("id"));
        var blockedPartial = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crPartialId}/audit", token, new AuditCompletionReceiptRequest()));
        blockedPartial.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedPartial.Content.ReadAsStringAsync());

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/mes/completions/{crPartialId}", token, new UpdateCompletionReceiptRequest
        {
            WarehouseId = fx.WhFgId,
            LocationId = fx.LocFgId,
            LotNo = "LOT-PARTIAL",
            Qty = 3m,
            FqcInspectionId = fqcPartialId
        }));
        var crPartialOk = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crPartialId}/audit", token, new AuditCompletionReceiptRequest()));
        crPartialOk.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
    }
}
