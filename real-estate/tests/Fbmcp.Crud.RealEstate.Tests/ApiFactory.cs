// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database.Tests;
using Fbmcp.Auth.Database;
using Microsoft.Extensions.Configuration;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Fbmcp.Auth;
using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>A clock the tests set.</summary>
public sealed class TestTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 3, 15, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// fbmcp-a, in memory. A token is <c>test:{user}:{role,role}</c>; anything else is unknown.
/// </summary>
internal sealed class TestAuthApiClient() : AuthApiClient(
    new HttpClient { BaseAddress = new Uri("http://fbmcp-a.test") },
    new MemoryCache(new MemoryCacheOptions()),
    Options.Create(new AuthOptions { ServiceUrl = new Uri("http://fbmcp-a.test"), Audience = "fbmcp-crud" }))
{
    public override Task<AuthUser?> IntrospectAsync(string token, CancellationToken ct)
    {
        string[] parts = token.Split(':');
        if (parts.Length != 3 || parts[0] != "test")
        {
            return Task.FromResult<AuthUser?>(null);
        }
        string[] roles = parts[2].Length == 0 ? [] : parts[2].Split(',');
        return Task.FromResult<AuthUser?>(new AuthUser("user-" + parts[1], parts[1], roles) { SignedInAt = DateTimeOffset.UtcNow });
    }

    /// <summary>Those who became owners.</summary>
    public List<string> Owners { get; } = [];

    public override Task<string?> OwnEmailAsync(string token, CancellationToken ct) =>
        Task.FromResult(token.Split(':')[1] is var user && user.StartsWith("unconfirmed", StringComparison.Ordinal) ? null : user + "@mail.test");

    public override Task BecomeOwnerAsync(string token, CancellationToken ct)
    {
        Owners.Add(token.Split(':')[1]);
        return Task.CompletedTask;
    }
}

/// <summary>The service that sends emails.</summary>
internal sealed class TestMail : IPortalMail
{
    public List<(string Email, HouseRole Role, string Token)> Invited { get; } = [];
    public List<(string User, CleaningNews News)> Told { get; } = [];
    public MailAnswer Answer { get; set; } = MailAnswer.Taken;
    public bool Available => true;

    public Task<MailAnswer> InviteAsync(string email, HouseRole role, string token, DateTimeOffset expiresAt, CancellationToken ct)
    {
        if (Answer == MailAnswer.Taken)
        {
            Invited.Add((email, role, token));
        }
        return Task.FromResult(Answer);
    }

    public Task<MailAnswer> TellAsync(string userId, CleaningNews news, CancellationToken ct)
    {
        if (Answer == MailAnswer.Taken)
        {
            Told.Add((userId, news));
        }
        return Task.FromResult(Answer);
    }
}

/// <summary>
/// The API on its own throwaway database. The server is FBMCP_CRUD_TEST_POSTGRES (default: localhost).
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = Options();

    /// <summary>Another copy of the API that already runs: this one uses its database.</summary>
    internal ApiFactory? Beside { get; init; }

    internal TestDatabase Database => Beside?.Database ?? _database;

    private readonly TestDatabase _database = new(Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost", "fbmcp_crud_re_test_");

    /// <summary>What the setup step and the program get: the database's accounts and the key service.</summary>
    internal IEnumerable<KeyValuePair<string, string?>> Settings => Database.Settings.Concat(TestKeys.Settings("houses"));

    public TestTime Time { get; } = new();

    internal TestMail Mail { get; } = new();

    /// <summary>Does everything that waits for the people who help owners.</summary>
    internal async Task TeamRound()
    {
        foreach (Func<TeamWork, Task<bool>> work in (Func<TeamWork, Task<bool>>[])[w => w.PlanAsync(default), w => w.FollowUpAsync(default), async w => { await w.RemindAsync(default); return false; }, w => w.MailAsync(default)])
        {
            bool more;
            do
            {
                await using AsyncServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateWorkerScope();
                more = await work(scope.ServiceProvider.GetRequiredService<TeamWork>());
            }
            while (more);
        }
    }

    /// <summary>Has <paramref name="owner"/> invite <paramref name="helper"/>, who accepts.</summary>
    internal async Task HelpAsync(string owner, string helper, HouseRole role, Guid house, bool contacts = false, bool codes = false)
    {
        await (await As(owner).Post("/api/v1/team/invitations", new InvitationInput(helper + "@mail.test", helper, role, [house], contacts, codes))).Read<InvitationDto>();
        using HttpResponseMessage r = await As(helper, "member").Post("/api/v1/team/invitations/accept", new AcceptInput(Mail.Invited[^1].Token));
        Assert.Equal(System.Net.HttpStatusCode.OK, r.StatusCode);
    }

    private static JsonSerializerOptions Options()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        CrudHost.ConfigureJson(o);
        return o;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach ((string name, string? value) in Settings.Where(s => s.Key != "ConnectionStrings:Migrations"))
        {
            builder.UseSetting(name, value);
        }
        builder.UseSetting("Auth:ServiceUrl", "http://fbmcp-a.test");
        builder.UseSetting("Auth:Audience", "fbmcp-crud");
        builder.ConfigureServices(s =>
        {
            // What owners write to guests comes from the service that keeps the messages; everything else comes from the portal.
            s.AddTestCaller(path => path.StartsWithSegments("/api/v1/message-threads") ? ServiceNames.Messages : ServiceNames.Gateway);
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Time);
            s.RemoveAll<AuthApiClient>();
            s.AddSingleton<AuthApiClient, TestAuthApiClient>();
            s.RemoveAll<IPortalMail>();
            s.AddSingleton<IPortalMail>(Mail);
            // The tests say when it works.
            s.Remove(s.Single(d => d.ImplementationType == typeof(TeamWorker)));
        });
        Configure(builder);
    }

    /// <summary>What a kind of test adds to the host.</summary>
    protected virtual void Configure(IWebHostBuilder builder)
    {
    }

    public async Task InitializeAsync()
    {
        if (Beside is not null)
        {
            _ = Server;
            return;
        }
        await Database.CreateAsync();
        await CrudHost.SetUpDatabaseAsync<RealEstateDbContext>(new ConfigurationBuilder().AddInMemoryCollection(Settings).Build(), DatabaseRules.All, o => new(o), PersonMarks.SealAsync);
        _ = Server; // Starts the host.
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        if (Beside is null)
        {
            await Database.DropAsync();
        }
    }

    /// <summary>The whole database, as the account that owns the tables: no row rule stops it.</summary>
    internal async Task Db(Func<RealEstateDbContext, Task> what)
    {
        await using var db = new RealEstateDbContext(new DbContextOptionsBuilder<RealEstateDbContext>()
            .UseNpgsql(Database.As(TestDatabase.Owner)).UseSnakeCaseNamingConvention()
            .UseSealing(Services, new RowSealer(Services.GetRequiredService<OwnerKeys>(), new DatabaseSession())).Options);
        await what(db);
    }

    /// <summary>A client signed in as <paramref name="user"/> with the viewer role.</summary>
    public HttpClient As(string user, string roles = "viewer")
    {
        HttpClient c = CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"test:{user}:{roles}");
        return c;
    }
}

internal static class HttpExtensions
{
    public static async Task<T> Read<T>(this HttpResponseMessage r)
    {
        string body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, ApiFactory.Json)!;
    }

    /// <summary>The rows of a list that is read a page at a time.</summary>
    public static async Task<IReadOnlyList<T>> Items<T>(this HttpResponseMessage r) => (await r.Read<PageOf<T>>()).Items;

    public static Task<HttpResponseMessage> Post<T>(this HttpClient c, string url, T body) => c.PostAsJsonAsync(url, body, ApiFactory.Json);

    public static Task<HttpResponseMessage> Put<T>(this HttpClient c, string url, T body) => c.PutAsJsonAsync(url, body, ApiFactory.Json);
}
