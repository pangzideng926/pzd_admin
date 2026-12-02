using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Admin.Tests.Unit.Framework;

public sealed record SamplePayload(long Id, long? ParentId, string Name);

public sealed class SamplePayloadValidator : AbstractValidator<SamplePayload>
{
    public SamplePayloadValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("名称不能为空");
    }
}

[ApiController]
[Route("api/v1/test-probe")]
public sealed class TestProbeController(ICurrentTenant currentTenant) : ControllerBase
{
    [HttpGet("public")]
    [AllowAnonymous]
    public ApiResult<string> Public() => ApiResult.Ok("public-ok");

    [HttpGet("auth-only")]
    public ApiResult<long?> AuthOnly() => ApiResult.Ok(currentTenant.TenantId);

    [HttpGet("perm")]
    [Permission("system:user:create")]
    public ApiResult<string> WithPerm() => ApiResult.Ok("perm-ok");

    [HttpGet("perm-standalone")]
    [Permission("lc:demo_order:other")]
    [Permission("lc:demo_order:action:close_order")]
    public ApiResult<string> WithStandalonePerm() => ApiResult.Ok("standalone-ok");

    [HttpPost("validate")]
    [AllowAnonymous]
    public ApiResult<SamplePayload> Validate([FromBody] SamplePayload body) => ApiResult.Ok(body);

    [HttpGet("biz-error")]
    [AllowAnonymous]
    public ApiResult ThrowBiz() => throw new BizException("业务规则冲突", code: 409, httpStatusCode: 409);

    [HttpGet("unhandled")]
    [AllowAnonymous]
    public ApiResult ThrowUnhandled() => throw new InvalidOperationException("SECRET_STACK_DETAIL_DO_NOT_LEAK");
}

public sealed class JwtAndPermissionFilterTests
{

    private sealed class StubPermissionProvider(IReadOnlySet<string> permissions) : IPermissionProvider
    {
        public Task<IReadOnlySet<string>> GetPermissionsAsync(long userId, long tenantId, CancellationToken ct = default)
            => Task.FromResult(permissions);
    }

    private sealed class RejectingTokenValidator : ITokenValidator
    {
        public Task<TokenValidationResult> ValidateAsync(ClaimsPrincipal principal, CancellationToken ct = default)
            => Task.FromResult(TokenValidationResult.Invalid("Token revoked"));
    }

    [Fact]
    public void JwtTokenService_ShouldIncludeAllClaimsAndHashRefreshToken()
    {
        using var factory = new TestWebAppFactory();
        var jwtService = factory.Services.GetRequiredService<JwtTokenService>();

        var result = jwtService.CreateAccessToken(new JwtUserClaims(
            UserId: 1234567890123456789L,
            TenantId: 99,
            OrgId: 55,
            Account: "alice",
            Client: AuthClients.App,
            IsSuperAdmin: false,
            IsTenantAdmin: true));

        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        parsed.Claims.First(c => c.Type == "sub").Value.Should().Be("1234567890123456789");
        parsed.Claims.First(c => c.Type == "tenant_id").Value.Should().Be("99");
        parsed.Claims.First(c => c.Type == "org_id").Value.Should().Be("55");
        parsed.Claims.First(c => c.Type == "account").Value.Should().Be("alice");
        parsed.Claims.First(c => c.Type == "client").Value.Should().Be("app");
        parsed.Claims.First(c => c.Type == "is_super_admin").Value.Should().Be("false");
        parsed.Claims.First(c => c.Type == "is_tenant_admin").Value.Should().Be("true");
        parsed.Claims.First(c => c.Type == "jti").Value.Should().Be(result.Jti);
        parsed.Claims.Any(c => c.Type == "iat").Should().BeTrue();

        var r1 = JwtTokenService.GenerateRefreshToken();
        var r2 = JwtTokenService.GenerateRefreshToken();
        r1.Should().NotBe(r2);
        JwtTokenService.HashRefreshToken(r1).Should().Be(JwtTokenService.HashRefreshToken(r1));
        JwtTokenService.HashRefreshToken(r1).Should().HaveLength(64);
    }

    [Fact]
    public void LongToStringJsonConverter_ShouldPreserveSnowflakePrecision()
    {
        const long snowflake = 1900123456789012345L;
        var payload = new SamplePayload(snowflake, null, "test");
        var json = JsonSerializer.Serialize(payload, AdminJsonOptions.Default);

        json.Should().Contain("\"1900123456789012345\"");
        json.Should().Contain("\"parentId\":null");

        var fromString = JsonSerializer.Deserialize<SamplePayload>(json, AdminJsonOptions.Default);
        fromString!.Id.Should().Be(snowflake);
        fromString.ParentId.Should().BeNull();

        var fromNumber = JsonSerializer.Deserialize<SamplePayload>(
            "{\"id\":42,\"parentId\":7,\"name\":\"num\"}",
            AdminJsonOptions.Default);
        fromNumber!.Id.Should().Be(42L);
        fromNumber.ParentId.Should().Be(7L);
    }

    private sealed record DatePayload(DateTime OccurredAt, DateTime? OptionalAt);

    [Fact]
    public void AdminJsonOptions_UtcDateTimeConverter_ShouldEmitZAndPreserveDateSemantics()
    {
        var unspecified = new DateTime(2026, 12, 2, 9, 30, 0, DateTimeKind.Unspecified);
        var json = JsonSerializer.Serialize(new DatePayload(unspecified, null), AdminJsonOptions.Default);

        json.Should().Contain("\"occurredAt\":\"2026-12-02T09:30:00.0000000Z\"");
        json.Should().Contain("\"optionalAt\":null");

        var fromOffset = JsonSerializer.Deserialize<DatePayload>(
            "{\"occurredAt\":\"2026-12-02T17:30:00+08:00\",\"optionalAt\":\"2026-12-02\"}",
            AdminJsonOptions.Default);
        fromOffset!.OccurredAt.Kind.Should().Be(DateTimeKind.Utc);
        fromOffset.OccurredAt.Should().Be(new DateTime(2026, 12, 2, 9, 30, 0, DateTimeKind.Utc));
        fromOffset.OptionalAt.Should().Be(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task PermissionFilter_TenantMiddleware_AndExceptionMiddleware_ShouldEnforceContracts()
    {
        using var baseFactory = new TestWebAppFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddControllers().AddApplicationPart(typeof(TestProbeController).Assembly);
                services.Replace(ServiceDescriptor.Scoped<ITokenValidator, DefaultTokenValidator>());
                services.AddScoped<IPermissionProvider>(_ => new StubPermissionProvider(new HashSet<string>
                {
                    "system:user:select",
                    "lc:demo_order:other"
                }));
                services.AddScoped<IValidator<SamplePayload>, SamplePayloadValidator>();
            });
        });

        var jwtService = factory.Services.GetRequiredService<JwtTokenService>();
        var client = factory.CreateClient();

        // Health endpoint
        var healthRes = await client.GetAsync("/api/v1/health");
        healthRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // AllowAnonymous
        (await client.GetAsync("/api/v1/test-probe/public")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Unauthenticated => 401
        var unauthRes = await client.GetAsync("/api/v1/test-probe/auth-only");
        unauthRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Normal user missing permission => 403 with code = 403 and data = null
        var normalToken = jwtService.CreateAccessToken(new JwtUserClaims(10, 1, 2, "bob", AuthClients.Web, false, false)).Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", normalToken);

        var forbiddenRes = await client.GetAsync("/api/v1/test-probe/perm");
        forbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var forbiddenJson = await forbiddenRes.Content.ReadFromJsonAsync<JsonElement>();
        forbiddenJson.GetProperty("code").GetInt32().Should().Be(403);
        forbiddenJson.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);

        // Standalone action requires BOTH other and action:{code}; having only other returns 403
        var standaloneForbiddenRes = await client.GetAsync("/api/v1/test-probe/perm-standalone");
        standaloneForbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Non-super-admin sending mismatched X-Tenant-Id => 403
        using var mismatchReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/test-probe/auth-only");
        mismatchReq.Headers.Add("X-Tenant-Id", "999");
        var mismatchRes = await client.SendAsync(mismatchReq);
        mismatchRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Super admin passes permission check and switches tenant via X-Tenant-Id
        var superToken = jwtService.CreateAccessToken(new JwtUserClaims(1, 1, 2, "super", AuthClients.Web, true, false)).Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
        (await client.GetAsync("/api/v1/test-probe/perm")).StatusCode.Should().Be(HttpStatusCode.OK);

        using var switchReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/test-probe/auth-only");
        switchReq.Headers.Add("X-Tenant-Id", "777");
        var switchRes = await client.SendAsync(switchReq);
        switchRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var switchJson = await switchRes.Content.ReadFromJsonAsync<JsonElement>();
        switchJson.GetProperty("data").GetString().Should().Be("777");

        // Validation filter => 400 with errors array
        var badValidation = await client.PostAsJsonAsync("/api/v1/test-probe/validate", new SamplePayload(1, null, ""));
        badValidation.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var valJson = await badValidation.Content.ReadFromJsonAsync<JsonElement>();
        valJson.GetProperty("data").GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("name");

        // BizException => 409
        var bizRes = await client.GetAsync("/api/v1/test-probe/biz-error");
        bizRes.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await bizRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetInt32().Should().Be(409);

        // Unhandled exception => 500 without stack trace
        var errRes = await client.GetAsync("/api/v1/test-probe/unhandled");
        errRes.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var errBody = await errRes.Content.ReadAsStringAsync();
        errBody.Should().NotContain("SECRET_STACK_DETAIL_DO_NOT_LEAK");
        errBody.Should().NotContain("InvalidOperationException");
    }

    [Fact]
    public async Task TokenValidator_ShouldRejectRevokedTokenWith401()
    {
        using var baseFactory = new TestWebAppFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddControllers().AddApplicationPart(typeof(TestProbeController).Assembly);
                services.AddScoped<ITokenValidator, RejectingTokenValidator>();
            });
        });

        var jwtService = factory.Services.GetRequiredService<JwtTokenService>();
        var token = jwtService.CreateAccessToken(new JwtUserClaims(10, 1, 2, "bob", AuthClients.Web, false, false)).Token;

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await client.GetAsync("/api/v1/test-probe/auth-only");
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SwaggerJson_ShouldRenderWithBearerAndTenantSecuritySchemesInDevelopment()
    {
        using var baseFactory = new TestWebAppFactory();
        using var factory = baseFactory.WithWebHostBuilder(b => b.UseEnvironment("Development"));
        var client = factory.CreateClient();

        var res = await client.GetAsync("/swagger/v1/swagger.json");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await res.Content.ReadAsStringAsync();
        json.Should().Contain("\"Bearer\"");
        json.Should().Contain("\"X-Tenant-Id\"");
    }

    [Fact]
    public void PermissionActions_ShouldExposeNineStandardActions_And_ParseStandardOrStandaloneCodes()
    {
        PermissionActions.All.Should().Equal(
            PermissionActions.Select,
            PermissionActions.Create,
            PermissionActions.Update,
            PermissionActions.Delete,
            PermissionActions.Import,
            PermissionActions.Export,
            PermissionActions.Audit,
            PermissionActions.Unaudit,
            PermissionActions.Other);

        PermissionActions.BuiltinDefinitions.Should().HaveCount(9);
        PermissionActions.IsStandardAction("unaudit").Should().BeTrue();
        PermissionActions.IsStandardAction("view").Should().BeFalse();

        PermissionActions.TryParse("system:user:select", out var std).Should().BeTrue();
        std.Scope.Should().Be("system:user");
        std.Action.Should().Be("select");
        std.IsStandalone.Should().BeFalse();
        std.StandaloneCode.Should().BeNull();

        PermissionActions.TryParse("lc:purchase_order:action:close_order", out var standalone).Should().BeTrue();
        standalone.Scope.Should().Be("lc:purchase_order");
        standalone.Action.Should().Be("action");
        standalone.IsStandalone.Should().BeTrue();
        standalone.StandaloneCode.Should().Be("close_order");

        PermissionActions.TryParse("invalid", out _).Should().BeFalse();
    }
}
