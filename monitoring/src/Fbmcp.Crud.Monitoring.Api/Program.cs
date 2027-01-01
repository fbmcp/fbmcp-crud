// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Monitoring.Api;
using Fbmcp.Crud.Monitoring.Api.Bridges;
using Fbmcp.Crud.Monitoring.Data;
using Microsoft.AspNetCore.DataProtection;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
if (DatabaseSetup.IsAsked(args))
{
    await CrudHost.SetUpDatabaseAsync<MonitoringDbContext>(builder.Configuration, DatabaseRules.All, o => new(o));
    return;
}

builder.AddServiceIdentity();
IServiceCollection s = builder.Services;
s.AddCrudHosting<MonitoringDbContext>(builder.Configuration, DatabaseRules.All, new CrudApiInfo(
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
RouteGroupBuilder api = await app.UseCrudHostingAsync(Calls.ByOperation, callers => callers
    // The webhooks of Jira and others are here too; everything else on these paths needs the token of a user.
    .Allow("/api/v1/incidents/bridges", ServiceNames.Gateway, ServiceNames.Proxy)
    .Allow(IncidentEndpoints.Alerts, ServiceNames.Core));
IncidentEndpoints.Map(api);
IncidentEndpoints.MapAlerts(app);
BridgeEndpoints.Map(api, app);

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
