using System.Reflection;
using System.Text;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Jobs;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using FluentValidation;
using Mapster;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;

namespace Admin.Framework;

public static class FrameworkServiceCollectionExtensions
{
    public static IServiceCollection AddAdminFramework(
        this IServiceCollection services,
        IConfiguration configuration,
        params Assembly[] validatorAssemblies)
    {
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.Configure<PeriodicJobOptions>(configuration.GetSection(PeriodicJobOptions.SectionName));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDbLockManager, DbLockManager>();
        services.AddHttpContextAccessor();

        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddScoped<ICurrentTenant, TenantContext>();
        services.AddScoped<IDataScopeContext, DataScopeContext>();
        services.AddSingleton<JwtTokenService>();

        services.TryAddScoped<ITokenValidator, DefaultTokenValidator>();
        services.TryAddScoped<IPermissionProvider, EmptyPermissionProvider>();
        services.TryAddScoped<IDataScopeProvider, DefaultDataScopeProvider>();
        services.TryAddScoped<ITenantExecutionProvider, EmptyTenantExecutionProvider>();

        services.AddSingleton<ChannelBackgroundLogQueue>();
        services.AddSingleton<IBackgroundLogQueue>(sp => sp.GetRequiredService<ChannelBackgroundLogQueue>());
        services.TryAddScoped<IBackgroundLogWriter, NullBackgroundLogWriter>();
        services.AddHostedService<LogQueueHostedService>();

        services.AddAdminSqlSugar();

        var jwtOptions = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey));

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidAudience = jwtOptions.Audience,
                    IssuerSigningKey = signingKey,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };

                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        if (context.Principal is null)
                        {
                            context.Fail("Missing principal.");
                            return;
                        }

                        var validator = context.HttpContext.RequestServices.GetRequiredService<ITokenValidator>();
                        var validationResult = await validator.ValidateAsync(
                            context.Principal,
                            context.HttpContext.RequestAborted);

                        if (!validationResult.IsValid)
                        {
                            context.Fail(validationResult.FailureReason ?? "Token has been invalidated.");
                        }
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        if (context.Response.HasStarted)
                            return;

                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.ContentType = "application/json; charset=utf-8";
                        await JsonSerializer.SerializeAsync(
                            context.Response.Body,
                            ApiResult.Fail(StatusCodes.Status401Unauthorized, "未登录或登录已过期")
                                .WithTraceId(TraceContext.CurrentTraceId),
                            AdminJsonOptions.Default);
                    }
                };
            });

        services.AddAuthorization();

        services.AddControllers(options =>
        {
            options.Filters.Add<PermissionAuthorizationFilter>();
            options.Filters.Add<FluentValidationFilter>();
            options.Filters.Add<OpLogActionFilter>();
        })
        .AddJsonOptions(options =>
        {
            AdminJsonOptions.Configure(options.JsonSerializerOptions);
        });

        services.ConfigureHttpJsonOptions(options =>
        {
            AdminJsonOptions.Configure(options.SerializerOptions);
        });

        if (validatorAssemblies.Length > 0)
        {
            services.AddValidatorsFromAssemblies(validatorAssemblies);
        }

        services.AddMapster();
        services.AddAdminSwagger();

        return services;
    }

    public static IApplicationBuilder UseAdminFramework(this IApplicationBuilder app)
    {
        app.UseMiddleware<TraceIdMiddleware>();
        app.UseMiddleware<GlobalExceptionMiddleware>();
        app.UseAuthentication();
        app.UseMiddleware<TenantResolutionMiddleware>();
        app.UseMiddleware<DataScopeMiddleware>();
        app.UseAuthorization();
        return app;
    }
}
