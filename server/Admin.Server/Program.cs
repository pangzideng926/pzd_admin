using Admin.Framework;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode;
using Admin.Server.Features.Print;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Logs;
using Admin.Server.Features.System.Roles;
using Admin.Server.Persistence;
using SqlSugar;

var builder = WebApplication.CreateBuilder(args);

builder.AddAdminSerilog();
builder.Services.AddAdminFramework(builder.Configuration, typeof(Program).Assembly);
builder.Services.AddAuthTenantServices();
builder.Services.AddOrgIamServices();
builder.Services.AddLogsServices();
builder.Services.AddLowCodeMetaServices();
builder.Services.AddLowCodeRuntimeServices();
builder.Services.AddLowCodeSqlAndPrefsServices();
builder.Services.AddFieldPermServices();
builder.Services.AddPrintServices();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
    DatabaseInitializer.Initialize(db);

    if (!app.Environment.IsEnvironment("Testing")
        || app.Configuration.GetValue<bool>("Database:SeedOnStartup"))
    {
        await DatabaseSeeder.SeedAsync(db);
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseAdminSwagger();
}

app.UseAdminFramework();
app.MapControllers();

app.Run();

public partial class Program { }
