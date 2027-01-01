// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;
using Fbmcp.Messages.Drafts;
using Fbmcp.Messages.Leaving;
using Fbmcp.Messages.Web;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
if (DatabaseSetup.IsAsked(args))
{
    await CrudHost.SetUpDatabaseAsync<MessagesDbContext>(builder.Configuration, DatabaseRules.All, o => new(o));
    return;
}
ConfigurationManager config = builder.Configuration;
builder.AddServiceIdentity();
IServiceCollection s = builder.Services;

// The portal users' tokens are meant for the houses' API, which gets the same token when the owner writes.
s.AddCrudHosting<MessagesDbContext>(config, DatabaseRules.All, new CrudApiInfo(
    "fbmcp-messages API", "Conversations with the guests of a user's houses. Every call sees only the signed-in user's.", "messages", ListsServer: false), seals: true);

s.AddSingleton(_ => CrudOptions.Read(config));
s.AddHttpContextAccessor();
s.AddTransient<IOwnerToken, RequestOwnerToken>();
s.AddHttpClient<CrudClient>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<CrudOptions>().BaseUrl;
    // Longer than fbmcp-crud itself waits for Channex, so its answer is not missed.
    http.Timeout = TimeSpan.FromSeconds(60);
}).ToService(ServiceNames.Houses);
s.AddScoped<CoOwnership>();
s.AddScoped<Reader>();
s.AddScoped<Writer>();
s.AddScoped<ConversationService>();
s.AddHostedService<ReaderWorker>();

s.AddSingleton(_ => AiOptions.Read(config));
// A long conversation on a server without a graphics card, which may still be busy with another one.
s.AddHttpClient<DraftModel>(http => http.Timeout = TimeSpan.FromMinutes(5)).ToModelServers();
s.AddScoped<DraftWork>();
s.AddHostedService<DraftWorker>();

s.AddSingleton(KeepingOptions.Read(config));
s.AddDailyDeletion<OldMessages>();
s.AddLeavers<MessagesLeaver>(config["Accounts:Url"]);

WebApplication app = builder.Build();
_ = app.Services.GetRequiredService<CrudOptions>();
_ = app.Services.GetRequiredService<AiOptions>();
RouteGroupBuilder api = await app.UseCrudHostingAsync(Calls.ByOperation);
// After the sign-in, and before anything of the user is read.
app.UseMiddleware<CoOwnership>();
ConversationEndpoints.Map(api);
api.MapAiChoice<MessagesDbContext>("messages", "getMessageAi", "saveMessageAi", sp => sp.GetRequiredService<AiOptions>().Enabled);
api.MapOwnData(MessagesOwnData.All);
api.MapKeepingPeriods(sp => [new("messages", sp.GetRequiredService<KeepingOptions>().Messages)]);

await app.RunAsync();

/// <summary>The host. Public for WebApplicationFactory in the tests.</summary>
public partial class Program;
