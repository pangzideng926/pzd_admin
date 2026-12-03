using Admin.Framework;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode;
using Admin.Server.Features.Dashboard;
using Admin.Server.Features.Documents;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Reports;
using Admin.Server.Features.LowCode;
using Admin.Server.Features.MasterData;
using Admin.Server.Features.Mes;
using Admin.Server.Features.Mes.Completion;
using Admin.Server.Features.Mes.Equipment;
using Admin.Server.Features.Mes.Execution;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.Materials;
using Admin.Server.Features.Mes.Materials.Services;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Onboarding;
using Admin.Server.Features.Pda;
using Admin.Server.Features.Print;
using Admin.Server.Features.Quality;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.StageInspections;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Logs;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.Warehouse.Opening;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.Picking;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.PutawayReplenish;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Stocktake;
using Admin.Server.Features.Warehouse.Stocktake.CycleCount;
using Admin.Server.Features.Warehouse.Transfer;
using Admin.Server.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;

var builder = WebApplication.CreateBuilder(args);

builder.AddAdminSerilog();
builder.Services.AddAdminFramework(builder.Configuration, typeof(Program).Assembly);
builder.Services.AddAuthTenantServices();
builder.Services.AddOrgIamServices();
builder.Services.AddLogsServices();
builder.Services.AddOutboxServices();
builder.Services.AddFileAndSerialServices(builder.Configuration);
builder.Services.AddParamAndTaskServices();
builder.Services.AddTaskOutboxIntegration();
builder.Services.AddLowCodeMetaServices();
builder.Services.AddLowCodeRuntimeServices();
builder.Services.AddLowCodeSqlAndPrefsServices();
builder.Services.AddFieldPermServices();
builder.Services.AddPrintServices();
builder.Services.AddMasterDataServices();
builder.Services.AddBarcodeServices();
builder.Services.AddInventoryServices();
builder.Services.AddInventoryReportServices();
builder.Services.AddDocumentKernelServices();
builder.Services.AddPurchaseServices();
builder.Services.AddSalesServices();
builder.Services.AddPickingServices();
builder.Services.AddOtherScrapServices();
builder.Services.AddTransferServices();
builder.Services.AddStocktakeServices();
builder.Services.AddCycleCountServices();
builder.Services.AddPutawayReplenishServices();
builder.Services.AddOpeningServices();
builder.Services.AddQualityServices();
builder.Services.AddQmsEngineServices();
builder.Services.AddQmsClosedLoopServices();
builder.Services.AddQmsStageInspectionServices();
builder.Services.AddMesServices();
builder.Services.AddMesWorkOrderServices();
builder.Services.AddMesMaterialServices();
builder.Services.AddMesExecutionServices();
builder.Services.AddMesCompletionServices();
builder.Services.AddMesEquipmentServices();
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IMesReportHook, MesReportBackflushHook>());
builder.Services.AddOnboardingServices();
builder.Services.AddPdaServices();
builder.Services.AddDashboardServices();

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

    await DocumentSerialNumberNamespaceMigrator.MigrateAsync(
        db,
        scope.ServiceProvider.GetRequiredService<IDocTypeRegistry>());

    await Admin.Server.Features.LowCode.Config.PageLookupEnhancementMigrator.MigrateAsync(db);

    await scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>().SyncAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseAdminSwagger();
}

app.UseAdminFramework();
app.MapControllers();

app.Run();

public partial class Program { }
