// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Conversations;
using Fbmcp.Messages.Data;
using Fbmcp.Messages.Leaving;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Messages.Tests;

#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class ConversationTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly MessagesApi _api = new();
    private HttpClient _c = null!;

    private StandInCrud Crud => _api.Crud;
    private DateTimeOffset Now => _api.Time.Now;

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _c = _api.As("host");
    }

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private static async Task<T> Ok<T>(Task<HttpResponseMessage> call)
    {
        HttpResponseMessage r = await call;
        string body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, CrudHost.Json)!;
    }

    private Task<PageOf<ConversationDto>> List(string query = "", HttpClient? c = null) => Ok<PageOf<ConversationDto>>((c ?? _c).GetAsync("/api/v1/conversations" + query));

    private Task<ConversationDetail> Get(string id, string query = "") => Ok<ConversationDetail>(_c.GetAsync($"/api/v1/conversations/{id}{query}"));

    private Task<HttpResponseMessage> Write(string id, string text, Guid? key = null, HttpClient? c = null) =>
        (c ?? _c).PostAsJsonAsync($"/api/v1/conversations/{id}/messages", new MessageInput(key ?? Guid.NewGuid(), text), CrudHost.Json);

    private async Task Post(string path) => Assert.Equal(HttpStatusCode.NoContent, (await _c.PostAsync("/api/v1/conversations/" + path, null)).StatusCode);

    [Fact]
    public async Task An_owner_sees_their_conversations_and_nobody_elses()
    {
        Crud.Talk("a", "host").Booking = new ConversationBooking(Guid.NewGuid(), "Grace Hopper", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 5), BookingStatus.Confirmed);
        Crud.Talk("b", "host");
        Crud.Talk("c", "else");
        Crud.Say("a", MessageFrom.Guest, "Is there parking?", Now.AddHours(-2), null, "attachments/photo-1");
        Crud.Say("b", MessageFrom.Platform, null, Now.AddHours(-1), new Inquiry(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 4), 2));
        Crud.Say("c", MessageFrom.Guest, "Secret", Now);
        await _api.Read();

        PageOf<ConversationDto> mine = await List();
        Assert.Equal(["b", "a"], mine.Items.Select(c => c.Id));
        Assert.Equal(2, mine.Total);
        Assert.Equal(("Grace", null, new MessageInquiry(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 4), 2)), (mine.Items[0].GuestName, mine.Items[0].Booking, mine.Items[0].Last!.Inquiry));
        Assert.Equal(("Grace Hopper", "Seaside flat", "Is there parking?", true, true),
            (mine.Items[1].GuestName, mine.Items[1].HouseName, mine.Items[1].Last!.Text, mine.Items[1].Waiting, mine.Items[1].Unread));
        Assert.Equal("a", Assert.Single((await List("?bookingId=" + mine.Items[1].Booking!.Id)).Items).Id);
        Assert.Equal("a", Assert.Single((await List("?houseId=" + mine.Items[1].HouseId)).Items).Id);
        Assert.Equal("b", Assert.Single((await List("?pageSize=1")).Items).Id);
        Assert.Equal("a", Assert.Single((await List("?pageSize=1&page=2")).Items).Id);
        Assert.Equal(new MessagesSummary(true, 2, 0, 2), await Ok<MessagesSummary>(_c.GetAsync("/api/v1/conversations/summary")));

        MessageDto photo = Assert.Single((await Get("a")).Messages);
        string file = $"/messages/{photo.Id}/files/";
        Assert.Equal("image/png", (await _c.GetAsync("/api/v1/conversations/a" + file + "0")).Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await _c.GetAsync("/api/v1/conversations/a" + file + "1")).StatusCode);

        HttpClient other = _api.As("else");
        Assert.Equal(["c"], (await List("", other)).Items.Select(c => c.Id));
        foreach (Func<Task<HttpResponseMessage>> call in (Func<Task<HttpResponseMessage>>[])
        [
            () => other.GetAsync("/api/v1/conversations/a"),
            () => other.PostAsync("/api/v1/conversations/a/opened", null),
            () => other.PostAsync("/api/v1/conversations/a/done", null),
            () => other.GetAsync("/api/v1/conversations/a" + file + "0"),
            () => Write("a", "Hi", c: other),
        ])
        {
            Assert.Equal(HttpStatusCode.NotFound, (await call()).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync("/api/v1/conversations")).StatusCode);
        Assert.Equal(0, Crud.Written);
    }

    [Fact]
    public async Task A_conversation_waits_until_it_is_answered_or_needs_no_answer()
    {
        Crud.Talk("a", "host");
        Crud.Say("a", MessageFrom.Guest, "Hello?", Now.AddMinutes(-5));
        await _api.Read();
        await Post("a/opened");
        ConversationDto c = (await List("?waiting=true")).Items.Single();
        Assert.True(c is { Waiting: true, Unread: false });
        await Post("a/done");
        Assert.Empty((await List("?waiting=true")).Items);

        _api.Time.Now += TimeSpan.FromMinutes(1);
        Crud.Say("a", MessageFrom.Guest, "One more thing", Now);
        await _api.Read();
        Assert.True((await List("?waiting=true")).Items.Single().Unread);

        // The owner answers in the platform's own app. Opening the conversation finds it, although nobody announced it.
        _api.Time.Now += TimeSpan.FromMinutes(2);
        Crud.Say("a", MessageFrom.Owner, "Yes", Now);
        Crud.Threads["a"].Taken = Crud.Threads["a"].Version;
        await _api.Read();
        Assert.Equal(1, (await List("?waiting=true")).Total);
        await Post("a/opened");
        await _api.Read();
        Assert.Equal(0, (await List("?waiting=true")).Total);
        Assert.Equal(["Hello?", "One more thing", "Yes"], (await Get("a")).Messages.Select(m => m.Text));
        ConversationDetail newest = await Get("a", "?count=1");
        Assert.Equal(("Yes", 3), (Assert.Single(newest.Messages).Text, newest.Total));
    }

    [Fact]
    public async Task A_long_conversation_is_read_whole_and_then_only_what_is_new()
    {
        Crud.PageSize = 10;
        Crud.Talk("a", "host");
        for (int i = 0; i < 35; i++)
        {
            Crud.Say("a", MessageFrom.Guest, "Message " + i, Now.AddDays(-1).AddMinutes(i));
        }
        // The first reading breaks off in the middle, so nothing of it is kept.
        int pages = 0;
        Crud.Fail = call => call.EndsWith("/messages", StringComparison.Ordinal) && ++pages == 3 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await _api.Do<Reader>(r => r.RunAsync(CancellationToken.None));
        Assert.Equal(0, (await List()).Total);
        Crud.Fail = null;
        await _api.Read();
        Assert.Equal(35, (await Get("a")).Total);

        Crud.Say("a", MessageFrom.Guest, "New", Now);
        Crud.Calls.Clear();
        await _api.Read();
        await _api.Read();
        Assert.Equal(36, (await Get("a")).Total);
        Assert.Equal(2, Crud.Calls.Count(c => c.EndsWith("a/messages", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Pressing_send_twice_sends_once_and_reading_it_back_does_not_double_it()
    {
        Crud.Talk("a", "host");
        Crud.Say("a", MessageFrom.Guest, "Is there parking?", Now.AddMinutes(-5));
        await _api.Read();
        var key = Guid.NewGuid();
        // The conversation is read while the answer is still on its way back.
        Crud.BeforeAnswer = _api.Read;
        HttpResponseMessage[] both = await Task.WhenAll(Write("a", " Yes, behind the house. ", key), Write("a", "Yes, behind the house.", key));
        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, Crud.Written);
        await _api.Read();
        ConversationDetail c = await Get("a");
        Assert.Equal([("Is there parking?", MessageFrom.Guest), ("Yes, behind the house.", MessageFrom.Owner)], c.Messages.Select(m => (m.Text!, m.From)));
        Assert.Equal((MessageState.Said, key), (c.Messages[1].State, c.Messages[1].Id));
        Assert.False(c.Conversation.Waiting);
        Assert.Equal(HttpStatusCode.BadRequest, (await Write("a", "  ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Write("a", new string('x', 10_001))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Write("a", "Hi", Guid.Empty)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_message_without_a_clear_answer_is_never_sent_again_by_itself(bool arrived)
    {
        Crud.Talk("a", "host");
        Crud.Say("a", MessageFrom.Guest, "Is there parking?", Now.AddMinutes(-5));
        await _api.Read();
        Crud.Fail = call => call.StartsWith("POST /api/v1/message-threads/a", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null;
        Assert.Equal(MessageState.Unsure, (await Ok<MessageDto>(Write("a", "Yes"))).State);
        Assert.Equal(HttpStatusCode.Conflict, (await Write("a", "Yes ")).StatusCode);
        Assert.Equal(1, Crud.Calls.Count(c => c.StartsWith("POST /api/v1/message-threads/a", StringComparison.Ordinal)));
        Crud.Fail = null;
        if (arrived)
        {
            Crud.Say("a", MessageFrom.Owner, "Yes", Now.AddSeconds(2));
        }
        for (int i = 0; i < 15; i++)
        {
            _api.Time.Now += TimeSpan.FromMinutes(6);
            await _api.Read();
        }
        ConversationDetail c = await Get("a");
        Assert.Equal((2, arrived ? MessageState.Said : MessageState.NotSent, !arrived), (c.Total, c.Messages[1].State, c.Conversation.Waiting));
        Assert.Equal(0, Crud.Written);
        if (!arrived)
        {
            // Now the owner may send it again, and the failed one goes away.
            Assert.Equal(MessageState.Said, (await Ok<MessageDto>(Write("a", "Yes"))).State);
            Assert.Equal((2, 1), ((await Get("a")).Total, Crud.Written));
        }
    }

    [Fact]
    public async Task A_refused_message_says_why_and_leaves_nothing_behind()
    {
        Crud.Talk("a", "host");
        Crud.Say("a", MessageFrom.Guest, "Hi", Now);
        await _api.Read();
        Crud.Fail = call => call.StartsWith("POST /api", StringComparison.Ordinal) ? StandInCrud.Ok(new WriteResult(WriteOutcome.NotSent, null, "Not accepted.")) : null;
        HttpResponseMessage r = await Write("a", "Hello");
        Assert.Equal((HttpStatusCode.Conflict, "\"Not accepted.\""), (r.StatusCode, await r.Content.ReadAsStringAsync()));
        Assert.Equal(1, (await Get("a")).Total);

        Crud.Fail = null;
        Crud.Threads["a"].Closed = true;
        Crud.Threads["a"].Version++;
        await _api.Read();
        Assert.Equal(HttpStatusCode.Conflict, (await Write("a", "Hello")).StatusCode);
        Assert.False((await Get("a")).Conversation.Waiting);
        Assert.Equal(0, Crud.Written);
    }

    [Fact]
    public async Task One_that_cannot_be_read_holds_up_no_other_and_a_deleted_house_takes_its_own_along()
    {
        Crud.Talk("a", "host");
        Crud.Talk("b", "host");
        Crud.Say("a", MessageFrom.Guest, "First", Now);
        Crud.Say("b", MessageFrom.Guest, "Second", Now);
        Crud.Fail = call => call.EndsWith("/a", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await _api.Read();
        Assert.Equal(["b"], (await List()).Items.Select(c => c.Id));
        Crud.Fail = null;
        await _api.Read();
        Assert.Equal(2, (await List()).Total);

        Crud.Threads["a"].Gone = true;
        Crud.Threads["a"].Version++;
        await _api.Read();
        Assert.Equal(["b"], (await List()).Items.Select(c => c.Id));
        await _api.Do<MessagesDbContext>(async db => Assert.Equal(1, await db.Messages.CountAsync()));

        // Without fbmcp-crud, what was said can still be read.
        Crud.Fail = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Equal(("Second", null), ((await List()).Items[0].Last!.Text, (await List()).Items[0].HouseName));
        Assert.Null((await Ok<MessagesSummary>(_c.GetAsync("/api/v1/conversations/summary"))).On);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _c.PostAsync("/api/v1/conversations/check", null)).StatusCode);
    }

    [Fact]
    public async Task An_empty_database_asks_for_everything_again()
    {
        Crud.Talk("a", "host").Taken = 1000;
        await _api.Do<Reader>(r => r.StartAsync(CancellationToken.None));
        await _api.Read();
        Assert.Equal(1, (await List()).Total);
        Crud.Calls.Clear();
        await _api.Do<Reader>(r => r.StartAsync(CancellationToken.None));
        Assert.Empty(Crud.Calls);
    }

    [Fact]
    public async Task The_OpenAPI_document_has_named_operations()
    {
        string json = await _c.GetStringAsync("/openapi/messages.json");
        Assert.Contains("\"listConversations\"", json, StringComparison.Ordinal);
        Assert.Contains("\"not-sent\"", json, StringComparison.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        string shape = JsonSerializer.Serialize(doc, Indented) + "\n";
        string file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/api/messages.openapi.json"));

        // FBMCP_CRUD_UPDATE_OPENAPI=1 refreshes the committed copy daph generates its client from.
        if (Environment.GetEnvironmentVariable("FBMCP_CRUD_UPDATE_OPENAPI") == "1")
        {
            await File.WriteAllTextAsync(file, shape);
        }
        Assert.Equal(await File.ReadAllTextAsync(file), shape);
    }

    [Fact]
    public async Task Someone_who_leaves_is_gone_and_the_others_keep_theirs()
    {
        Crud.Talk("a", "host");
        Crud.Talk("b", "else");
        Crud.Say("a", MessageFrom.Guest, "Is there parking?", Now);
        Crud.Say("b", MessageFrom.Guest, "Is there a lift?", Now);
        await _api.Read();
        await _api.Do<IForgetsPeople>(async l => Assert.Null(await l.ForgetAsync("user-host", CancellationToken.None)));
        await _api.Do<IForgetsPeople>(async l => Assert.Null(await l.ForgetAsync("user-host", CancellationToken.None)));
        Assert.Equal(0, (await List()).Total);
        Assert.Equal(1, (await List(c: _api.As("else"))).Total);
        await _api.Do<MessagesDbContext>(async db =>
        {
            Assert.Equal(["user-else"], await db.Conversations.Select(c => c.OwnerId).ToListAsync());
            Assert.Equal(["user-else"], await db.Database.SqlQuery<string>($"SELECT owner_id AS \"Value\" FROM owner_keys").ToListAsync());
            Assert.Equal(1, await db.Messages.CountAsync());
        });
    }

    [Fact]
    public async Task Old_messages_are_deleted_and_a_conversation_goes_with_its_last_one()
    {
        Crud.Talk("old", "host");
        Crud.Talk("new", "host");
        Crud.Say("old", MessageFrom.Guest, "Long ago", Now.AddDays(-366));
        Crud.Say("new", MessageFrom.Guest, "Long ago too", Now.AddDays(-366));
        Crud.Say("new", MessageFrom.Guest, "Lately", Now.AddDays(-364));
        await _api.Read();
        await _api.Do<IDeletesOld>(o => o.RunAsync(CancellationToken.None));
        Assert.Equal("new", Assert.Single((await List()).Items).Id);
        Assert.Equal("Lately", Assert.Single((await Get("new")).Messages).Text);
        Assert.Equal([new KeepingPeriod("messages", 365)], await Ok<List<KeepingPeriod>>(_c.GetAsync("/api/v1/keeping-periods")));
    }

    [Fact]
    public async Task The_copy_has_the_users_messages_and_every_table_is_decided()
    {
        Crud.Talk("a", "host");
        Crud.Talk("b", "else");
        Crud.Say("a", MessageFrom.Guest, "Is there parking?", Now);
        Crud.Say("b", MessageFrom.Guest, "Is there a lift?", Now);
        await _api.Read();
        using HttpResponseMessage r = await _c.PostAsync("/api/v1/own-data", null);
        string copy = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, copy);
        Assert.Contains("Is there parking?", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("Is there a lift?", copy, StringComparison.Ordinal);
        await _api.Do<MessagesDbContext>(db =>
        {
            Assert.Empty(MessagesOwnData.All.Undecided(db.Model));
            return Task.CompletedTask;
        });
    }
}
