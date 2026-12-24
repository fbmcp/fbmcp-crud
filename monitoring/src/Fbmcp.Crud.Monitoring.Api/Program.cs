// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Monitoring.Api;
using Fbmcp.Crud.Monitoring.Api.Bridges;
using Fbmcp.Crud.Monitoring.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

IServiceCollection s = builder.Services;
s.AddDbContext<MonitoringDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Database"))
    .UseSnakeCaseNamingConvention());
s.AddCrudHosting<MonitoringDbContext>(builder.Configuration, new CrudApiInfo(
    "fbmcp-crud monitoring incidents API",
    "Opt-in incident management for the Monitoring portal, with pluggable bridges to Jira and other ITSM systems."));

IDataProtectionBuilder dp = s.AddDataProtection().SetApplicationName("fbmcp-crud-monitoring");
if (builder.Configuration["Incidents:KeysDir"] is { Length: > 0 } keysDir)
{
    dp.PersistKeysToFileSystem(new DirectoryInfo(keysDir));
}
s.AddHttpClient("incident-bridge", c => c.Timeout = TimeSpan.FromSeconds(15));
s.AddSingleton<SecretProtector>();
s.AddSingleton<IIncidentBridge, JiraIncidentBridge>();
s.AddSingleton<IIncidentBridge, WebhookIncidentBridge>();
s.AddSingleton<BridgeRegistry>();
s.AddScoped<BridgeSyncService>();
s.AddHostedService<OutboxWorker>();

WebApplication app = builder.Build();
RouteGroupBuilder api = await app.UseCrudHostingAsync<MonitoringDbContext>();
IncidentEndpoints.Map(api);
BridgeEndpoints.Map(api, app);

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
