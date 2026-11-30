using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Storage;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Files;
using Admin.Server.Features.System.Files.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class FileAndSerialRuleTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset value) => _utcNow = value.ToUniversalTime();
    }

    private sealed class FileSerialAppHost : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        private readonly string _storageRoot;
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }
        public MutableTimeProvider TimeProvider { get; }
        public string StorageRoot => _storageRoot;

        public FileSerialAppHost(
            int maxSizeMb = 20,
            DateTimeOffset? initialUtc = null,
            Action<IServiceCollection>? configureTestServices = null)
        {
            _storageRoot = Path.Combine(Path.GetTempPath(), $"admin_file_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_storageRoot);
            TimeProvider = new MutableTimeProvider(initialUtc ?? DateTimeOffset.UtcNow);

            Factory = _baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:SeedOnStartup"] = "true",
                        ["FileStorage:RootPath"] = _storageRoot,
                        ["FileStorage:MaxSizeMb"] = maxSizeMb.ToString()
                    });
                });

                builder.ConfigureTestServices(services =>
                {
                    services.Replace(ServiceDescriptor.Singleton<TimeProvider>(TimeProvider));
                    using var sp = services.BuildServiceProvider();
                    var cfg = sp.GetRequiredService<IConfiguration>();
                    services.AddFileAndSerialServices(cfg);
                    configureTestServices?.Invoke(services);
                });
            });

            EnsureTables();
        }

        private void EnsureTables()
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(
                typeof(SysFile),
                typeof(SysFileBind),
                typeof(SysSerialRule),
                typeof(SysSerialCounter));
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
            try
            {
                if (Directory.Exists(_storageRoot))
                    Directory.Delete(_storageRoot, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup race on Windows
            }
        }
    }

    private sealed class CustomBizFileAccessChecker : IFileAccessChecker
    {
        public bool CanHandle(string bizType)
            => string.Equals(bizType, "custom:sop", StringComparison.Ordinal);

        public Task<bool> HasReadAccessAsync(
            long tenantId,
            long userId,
            SysFileBind bind,
            CancellationToken ct = default)
            => Task.FromResult(bind.BizId == 8888);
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

    private static async Task<HttpResponseMessage> UploadFileAsync(
        HttpClient client,
        string token,
        string fileName,
        byte[] bytes,
        string contentType = "application/octet-stream")
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(fileContent, "file", fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files/upload");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = form;
        return await client.SendAsync(req);
    }

    [Fact]
    public async Task LocalFileStorage_ShouldPreventPathTraversal_And_EnforceDefaultOptions()
    {
        var defaults = new FileStorageOptions();
        defaults.RootPath.Should().Be("storage");
        defaults.MaxSizeMb.Should().Be(20);
        defaults.AllowedExtensions.Should().Contain([".png", ".jpg", ".pdf", ".xlsx", ".csv", ".txt"]);

        var root = Path.Combine(Path.GetTempPath(), $"storage_sec_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var storage = new LocalFileStorage(Microsoft.Extensions.Options.Options.Create(new FileStorageOptions
            {
                RootPath = root
            }));

            string[] badKeys =
            [
                "../escape.txt",
                "..\\escape.txt",
                "tenant/1/../../escape.txt",
                "/etc/passwd",
                "C:\\Windows\\win.ini",
                ""
            ];

            foreach (var badKey in badKeys)
            {
                var act = async () =>
                {
                    await using var ms = new MemoryStream(Encoding.UTF8.GetBytes("bad"));
                    await storage.SaveAsync(badKey, ms);
                };
                await act.Should().ThrowAsync<Exception>($"storageKey '{badKey}' must be rejected");

                var readAct = async () => await storage.OpenReadAsync(badKey);
                await readAct.Should().ThrowAsync<Exception>($"storageKey '{badKey}' must be rejected on read");
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FileUpload_ShouldValidateExtensionsSizeEmpty_And_ComputeSha256UnderTenantPath()
    {
        var fixedTime = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        using var app = new FileSerialAppHost(maxSizeMb: 1, initialUtc: fixedTime);
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        long defaultTenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                defaultTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            }
        }

        // 1. Allowed extensions (.png, .jpg, .pdf, .xlsx, .csv, .txt) succeed with SHA256 & tenant/{tid}/yyyy/MM/ storageKey
        var samples = new[]
        {
            ("diagram.png", "image/png", Encoding.UTF8.GetBytes("PNG_FAKE_DATA_123")),
            ("photo.jpg", "image/jpeg", Encoding.UTF8.GetBytes("JPG_FAKE_DATA_456")),
            ("spec.pdf", "application/pdf", Encoding.UTF8.GetBytes("%PDF-1.4 sample")),
            ("sheet.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Encoding.UTF8.GetBytes("PK\x03\x04xlsx")),
            ("data.csv", "text/csv", Encoding.UTF8.GetBytes("a,b\n1,2\n")),
            ("readme.txt", "text/plain", Encoding.UTF8.GetBytes("hello file center"))
        };

        foreach (var (name, mime, content) in samples)
        {
            var res = await UploadFileAsync(client, adminToken, name, content, mime);
            res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
            var data = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            var expectedHash = Convert.ToHexStringLower(SHA256.HashData(content));

            data.GetProperty("name").GetString().Should().Be(name);
            data.GetProperty("ext").GetString().Should().Be(Path.GetExtension(name));
            long.Parse(data.GetProperty("size").GetString()!).Should().Be(content.Length);
            data.GetProperty("sha256").GetString().Should().Be(expectedHash);

            var storageKey = data.GetProperty("storageKey").GetString()!;
            storageKey.Should().StartWith($"tenant/{defaultTenantId}/2026/11/");
            storageKey.Should().EndWith(Path.GetExtension(name));

            var physicalPath = Path.Combine(app.StorageRoot, storageKey.Replace('/', Path.DirectorySeparatorChar));
            File.Exists(physicalPath).Should().BeTrue();
            (await File.ReadAllBytesAsync(physicalPath)).Should().Equal(content);
        }

        // 2. Dangerous extensions rejected with 400
        foreach (var dangerousName in new[] { "malware.exe", "script.bat", "run.sh", "payload.ps1" })
        {
            var badRes = await UploadFileAsync(client, adminToken, dangerousName, Encoding.UTF8.GetBytes("echo evil"));
            badRes.StatusCode.Should().Be(HttpStatusCode.BadRequest, dangerousName);
        }

        // 3. Empty file rejected with 400
        var emptyRes = await UploadFileAsync(client, adminToken, "empty.txt", []);
        emptyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. Oversized (> MaxSizeMb = 1MB) rejected with 400
        var bigBytes = new byte[1 * 1024 * 1024 + 128];
        Array.Fill(bigBytes, (byte)'A');
        var bigRes = await UploadFileAsync(client, adminToken, "too_big.txt", bigBytes);
        bigRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 5. Filename with traversal prefix never escapes storage root
        var travRes = await UploadFileAsync(client, adminToken, "../../nested/safe.txt", Encoding.UTF8.GetBytes("safe"));
        travRes.StatusCode.Should().Be(HttpStatusCode.OK, await travRes.Content.ReadAsStringAsync());
        var travKey = (await travRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("storageKey").GetString()!;
        travKey.Should().StartWith($"tenant/{defaultTenantId}/2026/11/");
        travKey.Should().NotContain("..");
    }

    [Fact]
    public async Task FileBindAndDownload_ShouldEnforceBizSelectPermission_UnboundRules_And_TenantIsolation()
    {
        using var app = new FileSerialAppHost(configureTestServices: services =>
        {
            services.AddScoped<IFileAccessChecker, CustomBizFileAccessChecker>();
        });
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // Seed 4 users in default tenant:
        // 1) uploader_user: no special file or biz permissions
        // 2) po_select_user: holds lc:po_file_test:select
        // 3) file_select_user: holds system:file:select only (no lc:po_file_test:select)
        // 4) noperm_user: no permissions
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var orgId = (await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted)).Id;
                var pwdHash = BCrypt.Net.BCrypt.HashPassword("Admin@123");

                var poSelectMenu = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = 0,
                    Type = MenuType.Button,
                    Title = "采购附件查看",
                    PermissionCode = "lc:po_file_test:select",
                    Sort = 1,
                    Visible = false,
                    Client = MenuClient.All
                };
                var sysFileSelectMenu = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = 0,
                    Type = MenuType.Button,
                    Title = "文件查看",
                    PermissionCode = "system:file:select",
                    Sort = 2,
                    Visible = false,
                    Client = MenuClient.All
                };
                await db.Insertable(new[] { poSelectMenu, sysFileSelectMenu }).ExecuteCommandAsync();
                await db.Insertable(new[]
                {
                    new SysTenantMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, MenuId = poSelectMenu.Id },
                    new SysTenantMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, MenuId = sysFileSelectMenu.Id }
                }).ExecuteCommandAsync();

                async Task CreateUserAsync(string account, long? menuId)
                {
                    var uId = SnowFlakeSingle.Instance.NextId();
                    await db.Insertable(new SysUser
                    {
                        Id = uId,
                        TenantId = tenantId,
                        OrgId = orgId,
                        Account = account,
                        PasswordHash = pwdHash,
                        Name = account,
                        Status = 1
                    }).ExecuteCommandAsync();

                    if (menuId.HasValue)
                    {
                        var rId = SnowFlakeSingle.Instance.NextId();
                        await db.Insertable(new SysRole
                        {
                            Id = rId,
                            TenantId = tenantId,
                            Name = account,
                            Code = $"role_{account}",
                            DataScope = DataScopeType.All,
                            Status = 1
                        }).ExecuteCommandAsync();
                        await db.Insertable(new SysUserRole
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            UserId = uId,
                            RoleId = rId
                        }).ExecuteCommandAsync();
                        await db.Insertable(new SysRoleMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            RoleId = rId,
                            MenuId = menuId.Value
                        }).ExecuteCommandAsync();
                    }
                }

                await CreateUserAsync("uploader_user", null);
                await CreateUserAsync("po_select_user", poSelectMenu.Id);
                await CreateUserAsync("file_select_user", sysFileSelectMenu.Id);
                await CreateUserAsync("noperm_user", null);
            }
        }

        var uploaderToken = await LoginAndGetTokenAsync(client, "default", "uploader_user", "Admin@123");
        var poSelectToken = await LoginAndGetTokenAsync(client, "default", "po_select_user", "Admin@123");
        var fileSelectToken = await LoginAndGetTokenAsync(client, "default", "file_select_user", "Admin@123");
        var noPermToken = await LoginAndGetTokenAsync(client, "default", "noperm_user", "Admin@123");

        // Unbound file uploaded by uploader_user
        var unboundBytes = Encoding.UTF8.GetBytes("UNBOUND_SECRET_BYTES");
        var unboundUpRes = await UploadFileAsync(client, uploaderToken, "draft.txt", unboundBytes, "text/plain");
        unboundUpRes.StatusCode.Should().Be(HttpStatusCode.OK, await unboundUpRes.Content.ReadAsStringAsync());
        var unboundFileId = (await unboundUpRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // Unauthenticated -> 401
        (await client.GetAsync($"/api/v1/files/{unboundFileId}/download")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Unbound: uploader, system:file:select, admin -> 200; noperm_user -> 403; cross-tenant admin -> 404
        var selfDl = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{unboundFileId}/download", uploaderToken));
        selfDl.StatusCode.Should().Be(HttpStatusCode.OK);
        (await selfDl.Content.ReadAsByteArrayAsync()).Should().Equal(unboundBytes);

        var filePermDl = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{unboundFileId}/download", fileSelectToken));
        filePermDl.StatusCode.Should().Be(HttpStatusCode.OK);
        (await filePermDl.Content.ReadAsByteArrayAsync()).Should().Equal(unboundBytes);

        var adminDl = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{unboundFileId}/download", adminToken));
        adminDl.StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{unboundFileId}/download", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var crossTenantUnbound = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{unboundFileId}/download", demoAdminToken));
        crossTenantUnbound.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);

        // Bind a contract file to bizType = "lc:po_file_test", bizId = 1001, fieldCode = "head.contract"
        var contractBytes = Encoding.UTF8.GetBytes("CONTRACT_PDF_CONTENT_V1");
        var contractUpRes = await UploadFileAsync(client, adminToken, "contract.pdf", contractBytes, "application/pdf");
        contractUpRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var contractFileId = (await contractUpRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var bindRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/files/bind", adminToken, new
        {
            fileId = contractFileId,
            bizType = "lc:po_file_test",
            bizId = 1001L,
            fieldCode = "head.contract"
        }));
        bindRes.StatusCode.Should().Be(HttpStatusCode.OK, await bindRes.Content.ReadAsStringAsync());

        // User holding lc:po_file_test:select -> 200 with exact bytes
        var poDl = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{contractFileId}/download", poSelectToken));
        poDl.StatusCode.Should().Be(HttpStatusCode.OK);
        (await poDl.Content.ReadAsByteArrayAsync()).Should().Equal(contractBytes);

        // User without lc:po_file_test:select (noperm_user and file_select_user) -> 403
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{contractFileId}/download", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{contractFileId}/download", fileSelectToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Cross-tenant user (even demo_admin) -> 404/403
        var crossTenantBound = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{contractFileId}/download", demoAdminToken));
        crossTenantBound.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);

        // by-biz query
        var byBizOk = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/files/by-biz?bizType=lc:po_file_test&bizId=1001&fieldCode=head.contract", poSelectToken));
        byBizOk.StatusCode.Should().Be(HttpStatusCode.OK, await byBizOk.Content.ReadAsStringAsync());
        var byBizItems = (await byBizOk.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        byBizItems.Should().HaveCount(1);
        byBizItems[0].GetProperty("id").GetString().Should().Be(contractFileId);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/files/by-biz?bizType=lc:po_file_test&bizId=1001", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Custom IFileAccessChecker extension point
        var sopBytes = Encoding.UTF8.GetBytes("SOP_DOC");
        var sopUpRes = await UploadFileAsync(client, adminToken, "sop.pdf", sopBytes, "application/pdf");
        var sopFileId = (await sopUpRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/files/bind", adminToken, new
        {
            fileId = sopFileId,
            bizType = "custom:sop",
            bizId = 8888L,
            fieldCode = "sop"
        }));
        var sopDl = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{sopFileId}/download", noPermToken));
        sopDl.StatusCode.Should().Be(HttpStatusCode.OK);
        (await sopDl.Content.ReadAsByteArrayAsync()).Should().Equal(sopBytes);

        // Delete unbound file by uploader -> 200, then download -> 404
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/files/{unboundFileId}", uploaderToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/files/{unboundFileId}/download", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SerialNumberGenerator_ShouldSupportPeriodResets_Rollback_CollisionRetry_And_Overflow422()
    {
        var initial = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
        using var app = new FileSerialAppHost(initialUtc: initial);

        long tenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            }

            await db.Insertable(new[]
            {
                new SysSerialRule { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "r_never", Name = "永不重置", Pattern = "NV-{seq:4}", ResetBy = SerialResetBy.Never },
                new SysSerialRule { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "r_day", Name = "按天重置", Pattern = "DY-{yyyyMMdd}-{seq:3}", ResetBy = SerialResetBy.Day },
                new SysSerialRule { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "r_month", Name = "按月重置", Pattern = "MN-{yyyyMM}-{seq:3}", ResetBy = SerialResetBy.Month },
                new SysSerialRule { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "r_year", Name = "按年重置", Pattern = "YR-{yyyy}-{seq:3}", ResetBy = SerialResetBy.Year },
                new SysSerialRule { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "r_two_digits", Name = "两位溢出测试规则", Pattern = "OV-{seq:2}", ResetBy = SerialResetBy.Never }
            }).ExecuteCommandAsync();
        }

        // 1. Never / Day / Month / Year period reset checks
        using (var scope = app.Factory.Services.CreateScope())
        {
            var gen = scope.ServiceProvider.GetRequiredService<ISerialNumberGenerator>();

            // Same day: 2026-11-30
            (await gen.NextAsync(tenantId, "r_never")).Should().Be("NV-0001");
            (await gen.NextAsync(tenantId, "r_day")).Should().Be("DY-20261130-001");
            (await gen.NextAsync(tenantId, "r_day")).Should().Be("DY-20261130-002");
            (await gen.NextAsync(tenantId, "r_month")).Should().Be("MN-202611-001");
            (await gen.NextAsync(tenantId, "r_year")).Should().Be("YR-2026-001");

            // Next day & next month: 2026-12-01
            app.TimeProvider.SetUtcNow(new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero));
            (await gen.NextAsync(tenantId, "r_never")).Should().Be("NV-0002");
            (await gen.NextAsync(tenantId, "r_day")).Should().Be("DY-20261201-001");
            (await gen.NextAsync(tenantId, "r_month")).Should().Be("MN-202612-001");
            (await gen.NextAsync(tenantId, "r_year")).Should().Be("YR-2026-002");

            // Next year: 2027-01-01
            app.TimeProvider.SetUtcNow(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
            (await gen.NextAsync(tenantId, "r_never")).Should().Be("NV-0003");
            (await gen.NextAsync(tenantId, "r_day")).Should().Be("DY-20270101-001");
            (await gen.NextAsync(tenantId, "r_month")).Should().Be("MN-202701-001");
            (await gen.NextAsync(tenantId, "r_year")).Should().Be("YR-2027-001");
        }

        // 2. Outer transaction rollback must NOT consume sequence number
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var gen = scope.ServiceProvider.GetRequiredService<ISerialNumberGenerator>();

            await db.Ado.BeginTranAsync();
            try
            {
                var rolledBackSerial = await gen.NextAsync(tenantId, "r_never");
                rolledBackSerial.Should().Be("NV-0004");
                await db.Ado.RollbackTranAsync();
            }
            catch
            {
                await db.Ado.RollbackTranAsync();
                throw;
            }

            var nextAfterRollback = await gen.NextAsync(tenantId, "r_never");
            nextAfterRollback.Should().Be("NV-0004");
        }

        // 3. Collision retry (up to 5 retries; fail with 422 if still colliding on 5th retry)
        using (var scope = app.Factory.Services.CreateScope())
        {
            var gen = scope.ServiceProvider.GetRequiredService<ISerialNumberGenerator>();

            // Current is 4; 0005, 0006, 0007 collide -> skips to 0008
            var occupied = new HashSet<string>(StringComparer.Ordinal) { "NV-0005", "NV-0006", "NV-0007" };
            var resolved = await gen.NextAsync(
                tenantId,
                "r_never",
                existsCheckAsync: (code, _) => Task.FromResult(occupied.Contains(code)));
            resolved.Should().Be("NV-0008");

            // Always collides -> throws BizException 422, and counter does not leak
            var collisionAct = async () => await gen.NextAsync(
                tenantId,
                "r_never",
                existsCheckAsync: (_, _) => Task.FromResult(true));
            var ex = (await collisionAct.Should().ThrowAsync<BizException>()).Which;
            ex.HttpStatusCode.Should().Be(422);

            (await gen.NextAsync(tenantId, "r_never")).Should().Be("NV-0009");
        }

        // 4. Overflow returns 422 with rule name, no truncation and no empty value
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var gen = scope.ServiceProvider.GetRequiredService<ISerialNumberGenerator>();

            SysSerialRule rule;
            using (db.WithoutTenantFilter())
            {
                rule = await db.Queryable<SysSerialRule>()
                    .Where(r => r.TenantId == tenantId && r.Code == "r_two_digits")
                    .FirstAsync();
            }
            await db.Insertable(new SysSerialCounter
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RuleId = rule.Id,
                Period = "ALL",
                Current = 98
            }).ExecuteCommandAsync();

            // 99th succeeds
            (await gen.NextAsync(tenantId, "r_two_digits")).Should().Be("OV-99");

            // 100th overflows -> 422 containing rule name
            var overflowAct = async () => await gen.NextAsync(tenantId, "r_two_digits");
            var ex = (await overflowAct.Should().ThrowAsync<BizException>()).Which;
            ex.HttpStatusCode.Should().Be(422);
            ex.Message.Should().Contain("两位溢出测试规则");
        }
    }

    [Fact]
    public async Task SerialNumberGenerator_RealSqliteFileDb_20ConcurrentTasks_ShouldProduceUniqueConsecutiveSerials()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"serial_conc_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath};Pooling=False";
        const long tenantId = 10001L;

        try
        {
            ISqlSugarClient CreateStandaloneClient()
            {
                return new SqlSugarClient(new ConnectionConfig
                {
                    DbType = DbType.Sqlite,
                    ConnectionString = connStr,
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                });
            }

            using (var initDb = CreateStandaloneClient())
            {
                initDb.DbMaintenance.CreateDatabase();
                await initDb.Ado.ExecuteCommandAsync("PRAGMA journal_mode=WAL;");
                initDb.CodeFirst.InitTables(typeof(SysSerialRule), typeof(SysSerialCounter));
                await initDb.Insertable(new SysSerialRule
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = "conc_po",
                    Name = "并发测试规则",
                    Pattern = "PO-{yyyyMMdd}-{seq:4}",
                    ResetBy = SerialResetBy.Day,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }

            var fixedTime = new MutableTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
            using var gate = new ManualResetEventSlim(false);

            var tasks = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
            {
                gate.Wait();
                using var db = CreateStandaloneClient();
                var generator = new SerialNumberGenerator(db, fixedTime);
                return await generator.NextAsync(tenantId, "conc_po");
            })).ToArray();

            gate.Set();
            var results = await Task.WhenAll(tasks);

            results.Should().HaveCount(20);
            results.Distinct(StringComparer.Ordinal).Should().HaveCount(20);
            var expected = Enumerable.Range(1, 20)
                .Select(i => $"PO-20261130-{i:D4}")
                .ToArray();
            results.Should().BeEquivalentTo(expected);
        }
        finally
        {
            try
            {
                if (File.Exists(dbPath)) File.Delete(dbPath);
                if (File.Exists($"{dbPath}-wal")) File.Delete($"{dbPath}-wal");
                if (File.Exists($"{dbPath}-shm")) File.Delete($"{dbPath}-shm");
            }
            catch
            {
                // Ignore temp cleanup
            }
        }
    }

    [Fact]
    public async Task SerialRuleMigrator_ShouldBeIdempotent_And_ContinueSeamlesslyViaLowCodeSerialGenerator()
    {
        var fixedTime = new DateTimeOffset(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);
        using var app = new FileSerialAppHost(initialUtc: fixedTime);

        long tenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;

                await db.Insertable(new LcSerialSeq
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    PageCode = "mig_po",
                    FieldCode = "order_no",
                    PeriodKey = "20261130",
                    CurrentValue = 7,
                    CreatedAt = fixedTime.UtcDateTime,
                    UpdatedAt = fixedTime.UtcDateTime
                }).ExecuteCommandAsync();
            }

            int baselineRuleCount;
            int baselineCounterCount;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                baselineRuleCount = await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync();
                baselineCounterCount = await db.Queryable<SysSerialCounter>().Where(c => !c.IsDeleted).CountAsync();
            }

            // First migration
            await SerialRuleMigrator.MigrateAsync(db);

            int ruleCountAfter1;
            int counterCountAfter1;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                ruleCountAfter1 = await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync();
                counterCountAfter1 = await db.Queryable<SysSerialCounter>().Where(c => !c.IsDeleted).CountAsync();
                ruleCountAfter1.Should().Be(baselineRuleCount + 1);
                counterCountAfter1.Should().Be(baselineCounterCount + 1);
                var migCode = SerialRuleCodeHelper.BuildLowCodeRuleCode("mig_po", "order_no");
                (await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted && r.Code == migCode).CountAsync()).Should().Be(1);
            }

            // Second migration: 100% idempotent
            await SerialRuleMigrator.MigrateAsync(db);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                (await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync()).Should().Be(ruleCountAfter1);
                (await db.Queryable<SysSerialCounter>().Where(c => !c.IsDeleted).CountAsync()).Should().Be(counterCountAfter1);
            }

            // Continue seamlessly via ILowCodeSerialGenerator -> 0008
            var lcSerialGen = scope.ServiceProvider.GetRequiredService<ILowCodeSerialGenerator>();
            var next = await lcSerialGen.NextAsync(tenantId, "mig_po", "order_no", template: null, operatorId: 1L);
            next.Should().Be("MIG_PO-20261130-0008");
        }
    }

    [Fact]
    public async Task SerialRulesApi_DeleteDocumentDoesNotRollbackCounter_And_PageConfigAttachmentControl_ShouldWork()
    {
        using var app = new FileSerialAppHost();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // 1. CRUD + Unique code per tenant + Preview + Cross-tenant isolation
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/serial-rules", adminToken, new
        {
            code = "SO_NO",
            name = "销售订单号",
            pattern = "SO-{yyyyMM}-{seq:4}",
            resetBy = "Month"
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var ruleId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // Duplicate code in same tenant -> 400
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/serial-rules", adminToken, new
        {
            code = "SO_NO",
            name = "重复规则",
            pattern = "SO-{seq:4}",
            resetBy = "Never"
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Same code in another tenant -> 200
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/serial-rules", demoToken, new
        {
            code = "SO_NO",
            name = "演示销售单号",
            pattern = "DSO-{seq:4}",
            resetBy = "Never"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Cross-tenant GET/PUT/DELETE -> 404
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/serial-rules/{ruleId}", demoToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/serial-rules/{ruleId}", demoToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Update rule
        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/serial-rules/{ruleId}", adminToken, new
        {
            code = "SO_NO",
            name = "销售订单号V2",
            pattern = "SO-{yyyyMM}-{seq:4}",
            resetBy = "Month"
        }));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateRes.Content.ReadAsStringAsync());

        // Non-admin without system:serial:* gets 403
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var orgId = (await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted)).Id;
                await db.Insertable(new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Account = "serial_noperm",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "无编号权限用户",
                    Status = 1
                }).ExecuteCommandAsync();
            }
        }

        var noPermToken = await LoginAndGetTokenAsync(client, "default", "serial_noperm", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/serial-rules", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/serial-rules", noPermToken, new
        {
            code = "X",
            name = "X",
            pattern = "X-{seq:3}",
            resetBy = "Never"
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Preview format
        var previewRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/serial-rules/SO_NO/preview", adminToken, new { }));
        previewRes.StatusCode.Should().Be(HttpStatusCode.OK, await previewRes.Content.ReadAsStringAsync());
        var previewText = (await previewRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("preview").GetString()!;
        previewText.Should().Be($"SO-{DateTime.UtcNow:yyyyMM}-0001");

        // 2. LowCode document creation + delete document -> counter MUST NOT roll back
        var pageConfig = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "serial_attach_doc",
                Name = "编号与附件单据",
                Layout = "single",
                Audit = "none",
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
                        Label = "单据编号",
                        DataType = "string",
                        Length = 64,
                        Control = "serial",
                        Required = true,
                        Unique = true,
                        Default = new FieldDefaultConfig
                        {
                            Type = "serial",
                            Value = JsonDocument.Parse("\"SA-{yyyyMMdd}-{seq:4}\"").RootElement
                        }
                    },
                    new FieldConfig
                    {
                        Code = "contract_file",
                        Label = "合同附件",
                        DataType = "string",
                        Length = 200,
                        Control = "attachment"
                    },
                    new FieldConfig
                    {
                        Code = "extra_files",
                        Label = "补充附件",
                        DataType = "text",
                        Control = "attachment"
                    }
                ]
            },
            Details = []
        };

        // Validate PageConfig attachment support on string & text, and rejection on int & bool
        PageConfigValidator.Validate(pageConfig).Should().BeEmpty();

        var badIntConfig = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "bad_attach_int", Name = "错误附件类型", Layout = "single", Audit = "none", OpenMode = "drawer" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields = [new FieldConfig { Code = "f1", Label = "错误附件", DataType = "int", Control = "attachment" }]
            }
        };
        PageConfigValidator.Validate(badIntConfig).Select(e => e.Code).Should().Contain("CONTROL_DATATYPE_MISMATCH");

        var badBoolConfig = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "bad_attach_bool", Name = "错误附件布尔", Layout = "single", Audit = "none", OpenMode = "drawer" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields = [new FieldConfig { Code = "f1", Label = "错误附件", DataType = "bool", Control = "attachment" }]
            }
        };
        PageConfigValidator.Validate(badBoolConfig).Select(e => e.Code).Should().Contain("CONTROL_DATATYPE_MISMATCH");

        // Publish & create 1st record -> delete -> create 2nd record -> serial must advance to 0002
        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = pageConfig }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var pageId = (await createPageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var publishRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        publishRes.StatusCode.Should().Be(HttpStatusCode.OK, await publishRes.Content.ReadAsStringAsync());

        var doc1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/serial_attach_doc", adminToken, new
        {
            contract_file = "1001"
        }));
        doc1Res.StatusCode.Should().Be(HttpStatusCode.OK, await doc1Res.Content.ReadAsStringAsync());
        var doc1Data = (await doc1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var doc1Id = doc1Data.GetProperty("id").GetString()!;
        doc1Data.GetProperty("doc_no").GetString().Should().Be($"SA-{DateTime.UtcNow:yyyyMMdd}-0001");

        // Delete 1st record
        var delRes = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/serial_attach_doc", adminToken, new
        {
            ids = new[] { doc1Id }
        }));
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, await delRes.Content.ReadAsStringAsync());

        // Create 2nd record -> must be 0002 (not 0001)
        var doc2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/serial_attach_doc", adminToken, new
        {
            contract_file = "1002"
        }));
        doc2Res.StatusCode.Should().Be(HttpStatusCode.OK, await doc2Res.Content.ReadAsStringAsync());
        var doc2Data = (await doc2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        doc2Data.GetProperty("doc_no").GetString().Should().Be($"SA-{DateTime.UtcNow:yyyyMMdd}-0002");
    }
}
