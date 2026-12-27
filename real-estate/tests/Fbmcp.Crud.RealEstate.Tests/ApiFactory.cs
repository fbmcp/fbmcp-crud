// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Fbmcp.Auth;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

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
    Options.Create(new AuthOptions { ServiceUrl = new Uri("http://fbmcp-a.test"), ServiceSecret = "s", Audience = "fbmcp-crud" }))
{
    public override Task<AuthUser?> IntrospectAsync(string token, CancellationToken ct)
    {
        string[] parts = token.Split(':');
        if (parts.Length != 3 || parts[0] != "test")
        {
            return Task.FromResult<AuthUser?>(null);
        }
        string[] roles = parts[2].Length == 0 ? [] : parts[2].Split(',');
        return Task.FromResult<AuthUser?>(new AuthUser("user-" + parts[1], parts[1], roles));
    }
}

/// <summary>
/// The API on its own throwaway database. The server is FBMCP_CRUD_TEST_POSTGRES (default: localhost).
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = Options();

    private readonly string _database = "fbmcp_crud_re_test_" + Guid.NewGuid().ToString("N")[..12];
    private readonly string _server = Environment.GetEnvironmentVariable("FBMCP_CRUD_TEST_POSTGRES") ?? "Host=localhost";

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
        builder.UseSetting("ConnectionStrings:Database", new NpgsqlConnectionStringBuilder(_server) { Database = _database }.ConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Auth:ServiceUrl", "http://fbmcp-a.test");
        builder.UseSetting("Auth:ServiceSecret", "s");
        builder.UseSetting("Auth:Audience", "fbmcp-crud");
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Time);
            s.RemoveAll<AuthApiClient>();
            s.AddSingleton<AuthApiClient, TestAuthApiClient>();
        });
        Configure(builder);
    }

    /// <summary>What a kind of test adds to the host.</summary>
    protected virtual void Configure(IWebHostBuilder builder)
    {
    }

    public async Task InitializeAsync()
    {
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_server) { Database = "postgres" }.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE {_database}", conn);
        await cmd.ExecuteNonQueryAsync();
        _ = Server; // Starts the host: migrations run.
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_server) { Database = "postgres" }.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_database} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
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
