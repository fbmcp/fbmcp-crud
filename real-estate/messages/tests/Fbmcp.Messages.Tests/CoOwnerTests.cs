// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fbmcp.Messages.Tests;

/// <summary>The conversations of a house that several people own: each of them reads and answers, and nobody who is no owner any more.</summary>
#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class CoOwnerTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string Conversations = "/api/v1/conversations";

    private readonly string _both = Guid.NewGuid().ToString();
    private readonly MessagesApi _api = new();

    public Task InitializeAsync() => _api.InitializeAsync();

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private async Task<string[]> Said(string user, string id)
    {
        using HttpResponseMessage r = await _api.As(user).GetAsync($"{Conversations}/{id}");
        return r.StatusCode == HttpStatusCode.NotFound ? [] : [.. (await r.Content.ReadFromJsonAsync<ConversationDetail>(CrudHost.Json))!.Messages.Select(m => m.Text!)];
    }

    private async Task<List<string>> List(string user) =>
        [.. (await _api.As(user).GetFromJsonAsync<PageOf<ConversationDto>>(Conversations, CrudHost.Json))!.Items.Select(c => c.Id).Order(StringComparer.Ordinal)];

    /// <summary>A conversation about a house that Anna gives to herself and Ben, and one that stays hers.</summary>
    private async Task Share()
    {
        _api.Crud.Talk("ours", "anna");
        _api.Crud.Talk("hers", "anna");
        _api.Crud.Say("ours", MessageFrom.Guest, "Is there parking?", _api.Time.Now.AddMinutes(-9));
        _api.Crud.Say("hers", MessageFrom.Guest, "Is it quiet?", _api.Time.Now.AddMinutes(-9));
        await _api.Read();
        await _api.As("anna").PostAsync($"{Conversations}/ours/done", null);
        _api.Crud.Threads["ours"].Owner = _both;
        _api.Crud.Threads["ours"].Version++;
        _api.Crud.Together["user-anna"] = [_both];
        _api.Crud.Together["user-ben"] = [_both];
    }

    [Fact]
    public async Task What_was_said_goes_with_the_house_even_when_the_platform_no_longer_knows_it()
    {
        await Share();
        _api.Crud.Fail = call => call.StartsWith("GET /internal/", StringComparison.Ordinal) && !call.EndsWith("/news", StringComparison.Ordinal) ? new(HttpStatusCode.NotFound) : null;
        await _api.Read();

        Assert.Equal(["Is there parking?"], await Said("ben", "ours"));
        Assert.Equal(["Is there parking?"], await Said("anna", "ours"));
        Assert.Equal(["hers", "ours"], await List("anna"));
        Assert.Equal(["ours"], await List("ben"));
        Assert.Empty(await Said("ben", "hers"));
        await _api.Do<MessagesDbContext>(async db =>
        {
            Conversation c = await db.Conversations.AsNoTracking().Include(x => x.Messages).SingleAsync(x => x.Id == "ours");
            Assert.Equal((_both, true, "Grace"), (c.OwnerId, c.Closed, c.GuestName!.Text));
            Assert.Equal(c.LastGuestAt, c.DoneAt);
            Assert.Equal([_both], await db.Database.SqlQuery<string>($"SELECT DISTINCT owner_id AS \"Value\" FROM messages WHERE conversation_id = 'ours'").ToListAsync());
        });
    }

    [Fact]
    public async Task Each_writes_and_the_other_reads_it_until_they_own_it_no_more()
    {
        await Share();
        await _api.Read();
        Assert.Equal(HttpStatusCode.OK, (await _api.As("ben").PostAsJsonAsync($"{Conversations}/ours/messages", new MessageInput(Guid.NewGuid(), "Yes, says Ben."), CrudHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.As("anna").PostAsJsonAsync($"{Conversations}/ours/messages", new MessageInput(Guid.NewGuid(), "And it is free."), CrudHost.Json)).StatusCode);
        Assert.Equal(["Is there parking?", "Yes, says Ben.", "And it is free."], (await Said("ben", "ours")).Order(StringComparer.Ordinal).OrderBy(t => t[0] == 'I' ? 0 : t[0] == 'Y' ? 1 : 2));
        Assert.Equal(3, (await Said("anna", "ours")).Length);
        Assert.Contains("says Ben", await (await _api.As("anna").PostAsync("/api/v1/own-data", null)).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        _api.Crud.Together["user-ben"] = [];
        Assert.Empty(await Said("ben", "ours"));
        Assert.Empty(await List("ben"));
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("ben").PostAsJsonAsync($"{Conversations}/ours/messages", new MessageInput(Guid.NewGuid(), "x"), CrudHost.Json)).StatusCode);
        Assert.DoesNotContain("parking", await (await _api.As("ben").PostAsync("/api/v1/own-data", null)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // While nobody can say who owns what, only what is theirs alone is shown.
        foreach (HttpStatusCode no in new[] { HttpStatusCode.ServiceUnavailable, HttpStatusCode.NotFound })
        {
            _api.Crud.Fail = _ => new(no);
            Assert.Equal(["hers"], await List("anna"));
        }
    }

    [Fact]
    public async Task The_database_gives_a_conversation_away_only_while_it_is_encrypted_anew()
    {
        await Share();
        PostgresException e = await Assert.ThrowsAsync<PostgresException>(() => _api.Do<MessagesDbContext>(db =>
            db.Database.ExecuteSqlAsync($"UPDATE conversations SET owner_id = {_both} WHERE id = 'ours'")));
        Assert.Equal(PostgresErrorCodes.RaiseException, e.SqlState);
    }
}
