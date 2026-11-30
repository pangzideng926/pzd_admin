using Admin.Framework;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Persistence;
using SqlSugar;

var builder = WebApplication.CreateBuilder(args);

builder.AddAdminSerilog();
builder.Services.AddAdminFramework(builder.Configuration, typeof(Program).Assembly);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
    DatabaseInitializer.Initialize(db);
}

if (app.Environment.IsDevelopment())
{
    app.UseAdminSwagger();
}

app.UseAdminFramework();
app.MapControllers();

app.Run();

public partial class Program { }
