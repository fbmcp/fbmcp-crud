// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Leaving;
using Fbmcp.Crud.RealEstate.Api.Messages;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
if (DatabaseSetup.IsAsked(args))
{
    await CrudHost.SetUpDatabaseAsync<RealEstateDbContext>(builder.Configuration, DatabaseRules.All, o => new(o), PersonMarks.SealAsync);
    return;
}

builder.AddServiceIdentity();
IServiceCollection s = builder.Services;
s.AddCrudHosting<RealEstateDbContext>(builder.Configuration, DatabaseRules.All, new CrudApiInfo(
    "fbmcp-crud real-estate API",
    "A user's own houses, their bookings, tenancies, prices, maintenance and money. Every call sees only the signed-in user's houses."), seals: true);
s.AddScoped<HouseAccess>();
s.AddScoped<HouseService>();
s.AddScoped<BookingService>();
s.AddScoped<TenancyService>();
s.AddScoped<PeopleService>();
s.AddScoped<PriceService>();
s.AddScoped<MaintenanceService>();
s.AddScoped<LedgerService>();
s.AddScoped<FactService>();
s.AddScoped<SummaryService>();
s.AddScoped<CalendarService>();
s.AddScoped<PortfolioService>();
s.AddScoped<MessageService>();
s.AddScoped<MessageRelay>();
s.AddCrudTeam<TeamDbContext>(builder.Configuration);
TeamSetup.AddServices(s);
LeavingSetup.AddServices(s, builder.Configuration);
ChannelSetup.AddServices(s, builder.Configuration);
ReviewSetup.AddServices(s, builder.Configuration);

WebApplication app = builder.Build();
RouteGroupBuilder api = await app.UseCrudHostingAsync(Calls.ByOperation, callers => callers
    .Allow("/api/v1", ServiceNames.Gateway, ServiceNames.HousesMcp)
    // The assistant reads neither codes nor who helps, and it invites nobody.
    .Allow("/api/v1/team", ServiceNames.Gateway)
    .Allow("/api/v1/support", ServiceNames.Gateway)
    .Allow("/api/v1/codes", ServiceNames.Gateway)
    .Allow("/api/v1" + OwnDataEndpoints.Path, ServiceNames.Gateway)
    .Allow("/api/v1/assigned", ServiceNames.Gateway)
    .Allow("/api/v1/message-threads", ServiceNames.Messages)
    .Allow("/api/v1/channel-events", ServiceNames.Proxy)
    .Allow("/internal/v1/message-threads", ServiceNames.Messages));
HouseEndpoints.Map(api);
BookingEndpoints.Map(api);
TenancyEndpoints.Map(api);
PeopleEndpoints.Map(api);
PriceEndpoints.Map(api);
MaintenanceEndpoints.Map(api);
LedgerEndpoints.Map(api);
FactEndpoints.Map(api);
SummaryEndpoints.Map(api);
CalendarEndpoints.Map(api);
PortfolioEndpoints.Map(api);
TeamSetup.Map(api);
ChannelEndpoints.Map(api, app);
ReviewEndpoints.Map(api);
api.MapAiChoice<RealEstateDbContext>("reviews", "getReviewAi", "saveReviewAi", sp => sp.GetRequiredService<ReviewAiOptions>().Enabled);
LeavingEndpoints.Map(api);
MessageEndpoints.Map(api);
MessageRelayEndpoints.Map(app);

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
