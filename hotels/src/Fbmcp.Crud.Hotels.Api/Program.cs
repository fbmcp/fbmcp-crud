// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Hotels.Api;
using Fbmcp.Crud.Hotels.Data;
using Microsoft.EntityFrameworkCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

IServiceCollection s = builder.Services;
s.AddDbContext<HotelsDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Database"))
    .UseSnakeCaseNamingConvention());
s.AddCrudHosting<HotelsDbContext>(builder.Configuration, new CrudApiInfo("fbmcp-crud hotels API", "Hotel reference records: properties, room inventory, monthly budgets/targets, and calendar/comp-set events."));

WebApplication app = builder.Build();
RouteGroupBuilder api = await app.UseCrudHostingAsync<HotelsDbContext>();
api.MapHotelEndpoints();

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
