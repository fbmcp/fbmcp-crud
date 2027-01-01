// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database.Tests;
using Fbmcp.Auth.Database;
using Microsoft.Extensions.Configuration;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;
using Fbmcp.Auth;
using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;
using Fbmcp.Messages.Drafts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Fbmcp.Messages.Tests;

/// <summary>A clock the tests set.</summary>
public sealed class TestTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 3, 15, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>fbmcp-a, in memory. A token is <c>test:{user}:{role}</c>; anything else is unknown.</summary>
internal sealed class TestAuthApiClient() : AuthApiClient(
    new HttpClient { BaseAddress = new Uri("http://fbmcp-a.test") },
    new MemoryCache(new MemoryCacheOptions()),
    Options.Create(new AuthOptions { ServiceUrl = new Uri("http://fbmcp-a.test"), Audience = "fbmcp-crud" }))
{
    public override Task<AuthUser?> IntrospectAsync(string token, CancellationToken ct) =>
        Task.FromResult(token.Split(':') is ["test", string user, string role] ? new AuthUser("user-" + user, user, role.Length == 0 ? [] : [role]) { SignedInAt = DateTimeOffset.UtcNow } : null);
}

/// <summary>fbmcp-crud's part for guests' messages, in memory: whose each conversation is, and what the platform has.</summary>
internal sealed class StandInCrud(TestTime time) : HttpMessageHandler
{
    private readonly Lock _lock = new();

    internal sealed class Thread
    {
        public required string Owner { get; set; }
        public Guid House { get; init; }
        public long Version { get; set; } = 1;
        public long Taken { get; set; }
        public bool Gone { get; set; }
        public bool Closed { get; set; }
        public ConversationBooking? Booking { get; set; }
        public ThreadHouse Known { get; set; } = new(false, new DateOnly(2026, 3, 15), null, []);
        public List<ThreadMessage> Said { get; } = [];
    }

    public Dictionary<string, Thread> Threads { get; } = [];

    /// <summary>The ids under which users own houses together, by user.</summary>
    public Dictionary<string, List<string>> Together { get; } = [];

    private bool Owns(string user, string owner) => owner == user || (Together.TryGetValue(user, out List<string>? t) && t.Contains(owner));

    public List<string> Calls { get; } = [];
    public int PageSize { get; set; } = 100;
    public int Written { get; private set; }

    /// <summary>Answers a call instead of doing it, when it returns something.</summary>
    public Func<string, HttpResponseMessage?>? Fail { get; set; }

    /// <summary>Runs after a message has arrived at the platform and before the answer goes back.</summary>
    public Func<Task>? BeforeAnswer { get; set; }

    public Thread Talk(string id, string user, Guid? house = null) =>
        Threads[id] = new Thread { Owner = "user-" + user, House = house ?? Guid.NewGuid() };

    public string Say(string id, MessageFrom from, string? text, DateTimeOffset at, Inquiry? inquiry = null, params string[] files)
    {
        Thread t = Threads[id];
        string made = $"{id}-{t.Said.Count + 1}";
        t.Said.Add(new ThreadMessage(made, from, text, at, files, inquiry));
        t.Version++;
        return made;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath, call = $"{request.Method} {path}";
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        bool service = request.Headers.Authorization is null;
        string? user = request.Headers.Authorization?.Parameter is { } token ? "user-" + token.Split(':')[1] : null;
        HttpResponseMessage answer;
        lock (_lock)
        {
            Calls.Add(call);
            answer = Fail?.Invoke(call) ?? (path.StartsWith("/internal/", StringComparison.Ordinal)
                ? service ? Internal(call, path.Split('/'), request.RequestUri, body) : new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : user is not null ? Mine(call, path.Split('/'), request.RequestUri, body, user) : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
        if (call.StartsWith("POST /api/v1/message-threads/", StringComparison.Ordinal) && BeforeAnswer is { } before)
        {
            await before();
        }
        return answer;
    }

    private HttpResponseMessage Internal(string call, string[] parts, Uri uri, string body)
    {
        if (parts[^1] == "news")
        {
            return Ok(Threads.Where(t => t.Value.Version > t.Value.Taken).OrderBy(t => t.Key, StringComparer.Ordinal).Take(int.Parse(Query(uri, "take")!, CultureInfo.InvariantCulture))
                .Select(t => new ThreadNews(t.Key, t.Value.Version, t.Value.Gone, t.Value.Gone ? null : t.Value.Owner, t.Value.House)).ToList());
        }
        if (parts[^1] == "again")
        {
            foreach (Thread t in Threads.Values)
            {
                t.Taken = 0;
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        Thread thread = Threads[parts[4]];
        if (parts[^1] == "taken")
        {
            var taken = System.Text.Json.JsonDocument.Parse(body).RootElement;
            if (taken.GetProperty("ok").GetBoolean())
            {
                thread.Taken = taken.GetProperty("version").GetInt64();
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        Assert.StartsWith("GET", call, StringComparison.Ordinal);
        if (parts[^1] == "house")
        {
            return Ok(thread.Known);
        }
        if (parts[^1] == "messages")
        {
            int page = int.Parse(Query(uri, "page")!, CultureInfo.InvariantCulture);
            List<ThreadMessage> on = [.. thread.Said.OrderByDescending(m => m.At).Skip((page - 1) * PageSize).Take(PageSize)];
            return Ok(new ThreadPage(on, on.Count == PageSize));
        }
        return Ok(new ThreadInfo(parts[4], "Grace", "Airbnb", thread.Closed));
    }

    private HttpResponseMessage Mine(string call, string[] parts, Uri uri, string body, string user)
    {
        switch (parts[^1])
        {
            case "owners":
                return Ok(Together.GetValueOrDefault(user) ?? []);
            case "status":
                return Ok(new { on = true });
            case "check":
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case "stays":
                string[] ids = HttpUtility.ParseQueryString(uri.Query).GetValues("id") ?? [];
                string? booking = Query(uri, "bookingId");
                return Ok(Threads.Where(t => Owns(user, t.Value.Owner) && !t.Value.Gone && (booking is null ? ids.Contains(t.Key) : t.Value.Booking?.Id.ToString() == booking))
                    .Select(t => new ThreadStay(t.Key, t.Value.House, "Seaside flat", t.Value.Booking)).ToList());
        }
        if (Threads.GetValueOrDefault(parts[4]) is not { Gone: false } thread || !Owns(user, thread.Owner))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        if (parts[^1] == "file")
        {
            Assert.Equal("attachments/photo-1", Query(uri, "path"));
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            r.Content.Headers.ContentType = new("image/png");
            return r;
        }
        Assert.StartsWith("POST", call, StringComparison.Ordinal);
        Written++;
        string text = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("text").GetString()!;
        return Ok(new WriteResult(WriteOutcome.Sent, Say(parts[4], MessageFrom.Owner, text, time.Now), null));
    }

    public static HttpResponseMessage Ok<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: CrudHost.Json) };

    private static string? Query(Uri uri, string name) => HttpUtility.ParseQueryString(uri.Query)[name];
}

/// <summary>The language model's server. A test says what it answers; it proves what is done with an answer, not that a model gives it.</summary>
internal sealed class StandInModel : HttpMessageHandler
{
    /// <summary>Every request: the server, what kind it was, its instructions and what it was about.</summary>
    public List<(string Server, string Kind, string Rules, string About)> Asked { get; } = [];

    /// <summary>What a guest asks, each with the id of a fact, <c>owner</c> or <c>unknown</c>.</summary>
    public Func<string, (string Language, bool Danger, (string Asks, string Answer)[] Questions)> Understand { get; set; } = _ => ("en", false, []);

    public Func<string, string> Reply { get; set; } = _ => "Parking is free.";
    public Func<string, string> English { get; set; } = t => "English: " + t;

    /// <summary>Answers instead, when it returns something.</summary>
    public Func<string, HttpResponseMessage?>? Fail { get; set; }

    /// <summary>Runs while the model thinks.</summary>
    public Func<string, Task>? During { get; set; }

    public string? Key { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Key = request.Headers.Authorization?.Parameter;
        JsonNode body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        string rules = body["messages"]![0]!["content"]!.GetValue<string>(), about = body["messages"]![1]!["content"]!.GetValue<string>();
        JsonNode fields = body["response_format"]!["json_schema"]!["schema"]!["properties"]!;
        string kind = fields["questions"] is not null ? "understand" : fields["reply"] is not null ? "reply" : "english";
        if (request.RequestUri!.Host == "dead.test")
        {
            throw new HttpRequestException("Nobody is there.");
        }
        lock (Asked)
        {
            Asked.Add((request.RequestUri.Host, kind, rules, about));
        }
        if (During is { } during)
        {
            await during(kind);
        }
        if (Fail?.Invoke(kind) is { } failed)
        {
            return failed;
        }
        var answer = new JsonObject();
        if (kind == "understand")
        {
            (string language, bool danger, (string Asks, string Answer)[] questions) = Understand(about);
            answer["language"] = language;
            answer["danger"] = danger;
            answer["questions"] = new JsonArray([.. questions.Select(q => new JsonObject { ["asks"] = q.Asks, ["answer"] = q.Answer })]);
        }
        else
        {
            answer[kind] = kind == "reply" ? Reply(about) : English(about["<text>".Length..^"</text>".Length]);
        }
        var all = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = answer.ToJsonString() } }) };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(all.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}

/// <summary>The service on its own throwaway database. The server is FBMCP_CRUD_TEST_POSTGRES (default: localhost).</summary>
public sealed class MessagesApi : WebApplicationFactory<Program>, IAsyncLifetime
{
    internal TestDatabase Database { get; } = new(Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost", "fbmcp_messages_test_");
    private StandInCrud? _crud;

    public TestTime Time { get; } = new();

    internal StandInModel Model { get; } = new();

    /// <summary>The model servers; empty: nothing is drafted.</summary>
    public string Ai { get; init; } = "";

    /// <summary>The drafts are written without a test asking for each.</summary>
    public bool Drafting { get; init; }

    /// <summary>The address in the settings is asked, not <see cref="Model"/>.</summary>
    public bool RealModel { get; init; }

    internal StandInCrud Crud => _crud ??= new StandInCrud(Time);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach ((string name, string? value) in Settings.Where(s => s.Key != "ConnectionStrings:Migrations"))
        {
            builder.UseSetting(name, value);
        }
        builder.UseSetting("Auth:ServiceUrl", "http://fbmcp-a.test");
        builder.UseSetting("Crud:BaseUrl", "https://fbmcp-crud.test");
        builder.UseSetting("Ai:Url", Ai);
        builder.UseSetting("Ai:Key", "a-key");
        builder.ConfigureServices(s =>
        {
            s.AddTestCaller(ServiceNames.Gateway);
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Time);
            s.RemoveAll<AuthApiClient>();
            s.AddSingleton<AuthApiClient, TestAuthApiClient>();
            s.AddHttpClient<CrudClient>().ConfigurePrimaryHttpMessageHandler(() => Crud).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            if (!RealModel)
            {
                s.AddHttpClient<DraftModel>().ConfigurePrimaryHttpMessageHandler(() => Model).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            }
            if (!Drafting)
            {
                s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DraftWorker)));
            }
            // The tests read step by step.
            s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ReaderWorker)));
        });
    }

    /// <summary>What the setup step and the program get: the database's accounts and the key service.</summary>
    internal IEnumerable<KeyValuePair<string, string?>> Settings => Database.Settings.Concat(TestKeys.Settings("messages"));

    public async Task InitializeAsync()
    {
        await Database.CreateAsync();
        await CrudHost.SetUpDatabaseAsync<MessagesDbContext>(new ConfigurationBuilder().AddInMemoryCollection(Settings).Build(), DatabaseRules.All, o => new(o));
        _ = Server; // Starts the host.
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        await Database.DropAsync();
    }

    public HttpClient As(string user, string role = "viewer")
    {
        HttpClient c = CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"test:{user}:{role}");
        return c;
    }

    /// <summary>What the service does by itself, or the whole database, which no row rule keeps from the account that owns the tables.</summary>
    internal async Task Do<T>(Func<T, Task> work)
        where T : notnull
    {
        if (work is Func<MessagesDbContext, Task> all)
        {
            await using var db = new MessagesDbContext(new DbContextOptionsBuilder<MessagesDbContext>()
                .UseNpgsql(Database.As(TestDatabase.Owner)).UseSnakeCaseNamingConvention()
                .UseSealing(Services, new RowSealer(Services.GetRequiredService<OwnerKeys>(), new DatabaseSession())).Options);
            await all(db);
            return;
        }
        await using AsyncServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateWorkerScope();
        await work(scope.ServiceProvider.GetRequiredService<T>());
    }

    /// <summary>Reads until nothing is left.</summary>
    internal async Task Read()
    {
        bool more = true;
        for (int i = 0; more; i++)
        {
            Assert.True(i < 50, "It reads for ever.");
            await Do<Reader>(async r => more = await r.RunAsync(CancellationToken.None));
        }
    }
}
