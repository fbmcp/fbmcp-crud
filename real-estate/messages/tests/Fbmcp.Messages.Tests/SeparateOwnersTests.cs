// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Messages.Tests;

#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
/// <summary>
/// Every call the API has, with a valid body, made by a user who is not the owner. A call that is not listed here fails
/// the test, so a new one cannot be forgotten.
/// </summary>
public sealed partial class SeparateOwnersTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string Conversations = "/api/v1/conversations";

    /// <summary>What counts for everyone and tells nothing of an owner. PermissionTests checks that only admins reach it.</summary>
    private static readonly string[] Installation = ["GET api/v1/ai/messages", "PUT api/v1/ai/messages"];

    private readonly MessagesApi _api = new();

    public Task InitializeAsync() => _api.InitializeAsync();

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    /// <summary>The address of each call about the conversation <c>id</c>, with its message, and its body.</summary>
    private static readonly Dictionary<string, (Func<string, Guid, string> Path, Func<object?>? Body)> Calls = new(StringComparer.Ordinal)
    {
        ["POST api/v1/own-data"] = ((_, _) => "/api/v1/own-data", null),
        ["GET api/v1/keeping-periods"] = ((_, _) => "/api/v1/keeping-periods", null),
        ["GET api/v1/conversations"] = ((_, _) => Conversations, null),
        ["GET api/v1/conversations/summary"] = ((_, _) => Conversations + "/summary", null),
        ["POST api/v1/conversations/check"] = ((_, _) => Conversations + "/check", null),
        ["GET api/v1/conversations/{id}"] = ((id, _) => $"{Conversations}/{id}", null),
        ["POST api/v1/conversations/{id}/opened"] = ((id, _) => $"{Conversations}/{id}/opened", null),
        ["POST api/v1/conversations/{id}/done"] = ((id, _) => $"{Conversations}/{id}/done", null),
        ["POST api/v1/conversations/{id}/messages"] = ((id, _) => $"{Conversations}/{id}/messages", () => new MessageInput(Guid.NewGuid(), "Hello")),
        ["GET api/v1/conversations/{id}/messages/{messageId:guid}/files/{number:int}"] = ((id, m) => $"{Conversations}/{id}/messages/{m}/files/0", null),
    };

    [Fact]
    public async Task No_call_shows_or_changes_anything_of_another_owner()
    {
        List<(string Call, bool Open)> routes = [.. _api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().SelectMany(e =>
            (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => ($"{m} {e.RoutePattern.RawText!.Trim('/')}",
                e.Metadata.GetMetadata<IAllowAnonymous>() is not null || e.Metadata.GetMetadata<IAuthorizeData>() is null)))];
        Assert.Equal(["GET health/live", "GET health/ready"], routes.Where(r => r.Open).Select(r => r.Call).Order(StringComparer.Ordinal));
        Assert.Equal(Calls.Keys.Concat(Installation).Order(StringComparer.Ordinal), routes.Select(r => r.Call).Where(c => c.Contains(" api/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        Guid house = Guid.NewGuid();
        _api.Crud.Talk("hers", "alice", house).Booking = new ConversationBooking(Guid.NewGuid(), "Guest of Alice", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 5), BookingStatus.Confirmed);
        _api.Crud.Talk("his", "bob");
        _api.Crud.Say("hers", MessageFrom.Guest, "Alice, is there parking?", _api.Time.Now, null, "attachments/photo-1");
        _api.Crud.Say("his", MessageFrom.Guest, "Hello", _api.Time.Now);
        await _api.Read();
        (string before, Guid message) = await Hers();

        HttpClient alice = _api.As("alice"), bob = _api.As("bob"), nobody = _api.CreateClient();
        var wrong = new List<string>();
        foreach ((string call, (Func<string, Guid, string> path, Func<object?>? body)) in Calls)
        {
            bool named = call.Contains('{', StringComparison.Ordinal);
            (HttpStatusCode Status, string Body) got = await Send(bob, call, path("hers", message), body?.Invoke());
            // Exactly what is said about something that nobody has, so that nobody learns that it exists.
            if (got.Body.Contains("Alice", StringComparison.Ordinal) || got.Body.Contains("hers", StringComparison.Ordinal)
                || (named && (got.Status != HttpStatusCode.NotFound || got != await Send(bob, call, path("nobodys", Guid.NewGuid()), body?.Invoke()))))
            {
                wrong.Add($"{call}: {got}");
            }
            if ((await Send(nobody, call, path("hers", message), body?.Invoke())).Status != HttpStatusCode.Unauthorized)
            {
                wrong.Add($"{call} without a sign-in");
            }
        }
        // Her file through his conversation, and her house and stay in a search.
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"{Conversations}/his/messages/{message}/files/0")).StatusCode);
        foreach (string query in (string[])["?houseId=" + house, "?bookingId=" + _api.Crud.Threads["hers"].Booking!.Id])
        {
            Assert.Equal(0, (await bob.GetFromJsonAsync<PageOf<ConversationDto>>(Conversations + query, CrudHost.Json))!.Total);
            Assert.Equal(1, (await alice.GetFromJsonAsync<PageOf<ConversationDto>>(Conversations + query, CrudHost.Json))!.Total);
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.Equal(before, (await Hers()).Rows);
        Assert.Equal(0, _api.Crud.Written);

        // The same calls work for the owner, so it was not the call that was wrong.
        foreach ((string call, (Func<string, Guid, string> path, Func<object?>? body)) in Calls)
        {
            Assert.True((int)(await Send(alice, call, path("hers", message), body?.Invoke())).Status is >= 200 and < 300, call);
        }
    }

    /// <summary>The same without this service's code: a query that forgets its filter gets nobody else's rows.</summary>
    [Fact]
    public async Task The_database_itself_keeps_the_owners_apart()
    {
        foreach (string user in (string[])["alice", "bob"])
        {
            _api.Crud.Talk("of-" + user, user);
            _api.Crud.Say("of-" + user, MessageFrom.Guest, "Hello", _api.Time.Now);
        }
        await _api.Read();
        var checks = new RowRuleChecks(_api.Database);

        Assert.Equal(["__EFMigrationsHistory", "ai_choice"], await checks.CommonTablesAsync());
        Assert.Empty(await checks.FaultsAsync("user-alice", "user-bob"));
    }

    /// <summary>The row rules hide that another user's message has this id, so the owner only hears to try again.</summary>
    [Fact]
    public async Task A_message_with_the_id_of_another_users_message_is_not_sent()
    {
        _api.Crud.Talk("hers", "alice");
        _api.Crud.Talk("his", "bob");
        _api.Crud.Say("hers", MessageFrom.Guest, "Hello", _api.Time.Now);
        _api.Crud.Say("his", MessageFrom.Guest, "Hello", _api.Time.Now);
        await _api.Read();
        (string before, Guid message) = await Hers();

        (HttpStatusCode status, string body) = await Send(_api.As("bob"), "POST x", $"{Conversations}/his/messages", new MessageInput(message, "Hello"));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("Write the message again.", body, StringComparison.Ordinal);
        Assert.Equal(0, _api.Crud.Written);
        Assert.Equal(before, (await Hers()).Rows);
    }

    private static async Task<(HttpStatusCode Status, string Body)> Send(HttpClient c, string call, string path, object? body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(call.Split(' ')[0]), path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: CrudHost.Json);
        }
        using HttpResponseMessage r = await c.SendAsync(request);
        return (r.StatusCode, Trace().Replace(await r.Content.ReadAsStringAsync(), ""));
    }

    private async Task<(string Rows, Guid Message)> Hers()
    {
        string rows = "";
        Guid message = default;
        await _api.Do<MessagesDbContext>(async db =>
        {
            message = await db.Messages.Where(m => m.ConversationId == "hers").Select(m => m.Id).SingleAsync();
            rows = string.Join('\n', await db.Database.SqlQuery<string>(
                $"SELECT to_jsonb(c)::text || to_jsonb(m)::text AS \"Value\" FROM conversations c JOIN messages m ON m.conversation_id = c.id WHERE c.id = 'hers'").ToListAsync());
        });
        return (rows, message);
    }

    [GeneratedRegex("""("traceId":"[^"]*")""")]
    private static partial Regex Trace();
}
