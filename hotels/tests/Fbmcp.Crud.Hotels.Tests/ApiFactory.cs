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
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Hotels.Api;
using Fbmcp.Crud.Hotels.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Fbmcp.Crud.Hotels.Tests;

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
}

/// <summary>
/// The API on its own throwaway database. The server is FBMCP_CRUD_TEST_POSTGRES (default: localhost).
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = Options();

    internal TestDatabase Database { get; } = new(Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost", "fbmcp_crud_hotels_test_");

    public TestTime Time { get; } = new();

    private static JsonSerializerOptions Options()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        CrudHost.ConfigureJson(o);
        return o;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach ((string name, string? value) in Database.Settings.Where(s => s.Key != "ConnectionStrings:Migrations"))
        {
            builder.UseSetting(name, value);
        }
        builder.UseSetting("Auth:ServiceUrl", "http://fbmcp-a.test");
        builder.UseSetting("Auth:Audience", "fbmcp-crud");
        builder.ConfigureServices(s =>
        {
            s.AddTestCaller(ServiceNames.Gateway);
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Time);
            s.RemoveAll<AuthApiClient>();
            s.AddSingleton<AuthApiClient, TestAuthApiClient>();
        });
    }

    public async Task InitializeAsync()
    {
        await Database.CreateAsync();
        await CrudHost.SetUpDatabaseAsync<HotelsDbContext>(new ConfigurationBuilder().AddInMemoryCollection(Database.Settings).Build(), DatabaseRules.All, o => new(o));
        _ = Server; // Starts the host.
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        await Database.DropAsync();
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

    public static Task<HttpResponseMessage> Post<T>(this HttpClient c, string url, T body) => c.PostAsJsonAsync(url, body, ApiFactory.Json);

    public static Task<HttpResponseMessage> Put<T>(this HttpClient c, string url, T body) => c.PutAsJsonAsync(url, body, ApiFactory.Json);
}
