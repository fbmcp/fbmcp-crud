// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

IServiceCollection s = builder.Services;
s.AddDbContext<RealEstateDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Database"))
    .UseSnakeCaseNamingConvention());
s.AddCrudHosting<RealEstateDbContext>(builder.Configuration, new CrudApiInfo(
    "fbmcp-crud real-estate API",
    "A user's own houses, their bookings, tenancies, prices, maintenance and money. Every call sees only the signed-in user's houses."));
s.AddScoped<Summaries>();
ChannelEndpoints.AddServices(s, builder.Configuration);
ReviewEndpoints.AddServices(s, builder.Configuration);

WebApplication app = builder.Build();
RouteGroupBuilder api = await app.UseCrudHostingAsync<RealEstateDbContext>();
HouseEndpoints.Map(api);
BookingEndpoints.Map(api);
TenancyEndpoints.Map(api);
PriceEndpoints.Map(api);
MaintenanceEndpoints.Map(api);
LedgerEndpoints.Map(api);
SummaryEndpoints.Map(api);
CalendarEndpoints.Map(api);
PortfolioEndpoints.Map(api);
ChannelEndpoints.Map(api, app);
ReviewEndpoints.Map(api);

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
