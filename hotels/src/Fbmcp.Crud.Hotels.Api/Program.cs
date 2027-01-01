// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Hotels.Api;
using Fbmcp.Crud.Hotels.Data;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
if (DatabaseSetup.IsAsked(args))
{
    await CrudHost.SetUpDatabaseAsync<HotelsDbContext>(builder.Configuration, DatabaseRules.All, o => new(o));
    return;
}

builder.AddServiceIdentity();
IServiceCollection s = builder.Services;
s.AddCrudHosting<HotelsDbContext>(builder.Configuration, DatabaseRules.All, new CrudApiInfo("fbmcp-crud hotels API", "Hotel reference records: properties, room inventory, monthly budgets/targets, and calendar/comp-set events."));

WebApplication app = builder.Build();
RouteGroupBuilder api = await app.UseCrudHostingAsync(Calls.ByOperation);
api.MapHotelEndpoints();

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
