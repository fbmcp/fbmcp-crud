// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Messages;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Tests;

#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class MessageTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string Threads = "/internal/v1/message-threads";

    private readonly ChannelApi _api = new(false, ("Messages", "true"));
    private HttpClient _c = null!;
    private HttpClient _service = null!;

    private StandInChannex Channex => _api.Channex;
    private DateTimeOffset Now => _api.Time.Now;

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _c = _api.As("host");
        _service = _api.CreateClient();
        _service.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Messages);
    }

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private async Task<(Guid Id, string Property)> Linked(string name = "Seaside flat", HttpClient? owner = null)
    {
        HttpClient c = owner ?? _c;
        HouseDto h = await (await c.Post("/api/v1/houses", new HouseInput(
            name, "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null,
            City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens",
            ContactEmail: "host@example.test", ContactPhone: "+30 210 0000000"))).Read<HouseDto>();
        await (await c.PostAsync($"/api/v1/houses/{h.Id}/channel", null)).Read<ChannelStatusDto>();
        await _api.Round();
        string property = "";
        await _api.Do<RealEstateDbContext>(async db => property = (await db.Channels.FirstAsync(x => x.HouseId == h.Id)).PropertyId!);
        Channex.Link("AirBNB", active: true, "Payout Amount", property);
        await _api.Round();
        return (h.Id, property);
    }

    /// <summary>Looks through every house that is due.</summary>
    private async Task Look()
    {
        bool more = true;
        for (int i = 0; more; i++)
        {
            Assert.True(i < 50, "It looks for ever.");
            await _api.Do<ChannelMessages>(async m => more = await m.RunAsync(CancellationToken.None));
        }
    }

    private async Task<List<ThreadNews>> News() => await (await _service.GetAsync(Threads + "/news?take=100")).Read<List<ThreadNews>>();

    private async Task Take(ThreadNews n, bool ok = true) => (await _service.Post($"{Threads}/{n.Id}/taken", new ThreadTaken(n.Version, ok))).EnsureSuccessStatusCode();

    private async Task TakeAll()
    {
        foreach (ThreadNews n in await News())
        {
            await Take(n);
        }
    }

    private async Task Announce(string name, string property, object payload)
    {
        using HttpClient channex = _api.CreateClient();
        channex.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
        channex.DefaultRequestHeaders.Add(ChannelEndpoints.SecretHeader, ChannelApi.Secret);
        (await channex.PostAsJsonAsync("/api/v1/channel-events", new Dictionary<string, object> { ["event"] = name, ["property_id"] = property, ["payload"] = payload })).EnsureSuccessStatusCode();
    }

    private async Task<List<ThreadStayDto>> Stays(string query, HttpClient? c = null) =>
        await (await (c ?? _c).GetAsync("/api/v1/message-threads/stays?" + query)).Read<List<ThreadStayDto>>();

    [Fact]
    public async Task An_announced_message_is_news_until_it_is_taken_however_often_it_is_announced()
    {
        (Guid house, string p) = await Linked();
        string t = Channex.Talk(p, "Grace");
        Channex.Say(t, "guest", "Is there parking?", Now, null, "attachments/photo-1");
        await Announce("message", p, new { message_thread_id = t });
        await Announce("message", p, new { message_thread_id = t });

        ThreadNews n = Assert.Single(await News());
        Assert.Equal((t, false, "user-host", house), (n.Id, n.Gone, n.OwnerId, n.HouseId));
        Assert.Equal(new ThreadDto(t, "Grace", "Airbnb", false), await (await _service.GetAsync($"{Threads}/{t}")).Read<ThreadDto>());
        ThreadPage page = await (await _service.GetAsync($"{Threads}/{t}/messages")).Read<ThreadPage>();
        Assert.False(page.More);
        ThreadMessageDto m = Assert.Single(page.Messages);
        Assert.Equal((MessageFrom.Guest, "Is there parking?", "attachments/photo-1"), (m.From, m.Text, m.Files.Single()));

        // One that arrives while the conversation is read is not lost.
        await Announce("message", p, new { message_thread_id = t });
        await Take(n);
        ThreadNews later = Assert.Single(await News());
        await Take(later);
        await Take(n);
        Assert.Empty(await News());
    }

    [Fact]
    public async Task What_nobody_announced_is_found_once_a_day_also_in_an_old_conversation()
    {
        (_, string p) = await Linked();
        string old = Channex.Talk(p, "Grace");
        Channex.Say(old, "guest", "Hello", Now.AddDays(-40));
        for (int i = 0; i < 120; i++)
        {
            Channex.Say(Channex.Talk(p, "Guest " + i), "guest", "Hi", Now.AddDays(-1));
        }
        await Look();
        Assert.Equal(100, (await News()).Count);
        await TakeAll();
        await TakeAll();
        Assert.Empty(await News());

        // The account was just linked, so it is looked through again after an hour. Nothing changed.
        _api.Time.Now += TimeSpan.FromHours(2);
        await Look();
        Assert.Empty(await News());

        // The owner answers in Airbnb's own app.
        Channex.Say(old, "property", "Welcome!", Now);
        await Look();
        Assert.Empty(await News());
        _api.Time.Now += TimeSpan.FromHours(25);
        await Look();
        Assert.Equal(old, Assert.Single(await News()).Id);

        // Or they ask to look now.
        await TakeAll();
        Channex.Say(old, "property", "Anything else?", Now);
        (await _api.As("else").PostAsync("/api/v1/message-threads/check", null)).EnsureSuccessStatusCode();
        await Look();
        Assert.Empty(await News());
        (await _c.PostAsync("/api/v1/message-threads/check", null)).EnsureSuccessStatusCode();
        await Look();
        Assert.Equal(old, Assert.Single(await News()).Id);
    }

    [Fact]
    public async Task A_question_before_booking_gets_its_stay_when_the_guest_books()
    {
        (Guid house, string p) = await Linked();
        string t = Channex.Talk(p, "Grace");
        Channex.Say(t, "system", "inquiry", Now, JsonNode.Parse("""{"booking_details":{"checkin_date":"2026-05-01","checkout_date":"2026-05-04","number_of_guests":2}}"""));
        await Announce("inquiry", p, new { message_thread_id = t });
        ThreadMessageDto asked = Assert.Single((await (await _service.GetAsync($"{Threads}/{t}/messages")).Read<ThreadPage>()).Messages);
        Assert.Equal((MessageFrom.Platform, null, new InquiryDto(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 4), 2)), (asked.From, asked.Text, asked.Inquiry));
        ThreadStayDto before = Assert.Single(await Stays("id=" + t));
        Assert.Equal((house, "Seaside flat", null), (before.HouseId, before.HouseName, before.Booking));

        await TakeAll();
        Channex.Assign(t, "stay-1");
        // The conversation learns of it before the booking itself arrives.
        await Announce("message_thread_booking_assigned", p, new { message_thread_id = t, booking_id = "stay-1" });
        Assert.Single(await News());
        Assert.Null(Assert.Single(await Stays("id=" + t)).Booking);
        Channex.Sell(p, "stay-1", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 4), ota: "Airbnb");
        await _api.Read();
        ThreadBookingDto stay = Assert.Single(await Stays("id=" + t)).Booking!;
        Assert.Equal(("Grace Hopper", new DateOnly(2026, 5, 1)), (stay.GuestName, stay.CheckIn));
        Assert.Equal(t, Assert.Single(await Stays("bookingId=" + stay.Id)).ThreadId);
        Assert.Empty(await Stays("bookingId=" + stay.Id, _api.As("else")));
    }

    [Fact]
    public async Task What_only_booked_guests_may_know_leaves_only_during_a_confirmed_stay()
    {
        (Guid house, string p) = await Linked();
        (await _c.Post($"/api/v1/houses/{house}/facts", new FactInput("Parking is free.", null, "Not on Fridays.", null, FactAudience.Anyone))).EnsureSuccessStatusCode();
        (await _c.Post($"/api/v1/houses/{house}/facts", new FactInput("The code is 4827.", "How do I get in?", null, null, FactAudience.Booked))).EnsureSuccessStatusCode();
        string t = Channex.Talk(p, "Grace"), url = $"{Threads}/{t}/house";
        await Announce("message", p, new { message_thread_id = t });
        async Task<ThreadHouseDto> Read() => await (await _service.GetAsync(url)).Read<ThreadHouseDto>();

        ThreadHouseDto asks = await Read();
        Assert.Equal((false, null, new ThreadFact("Parking is free.", null, "Not on Fridays.")), (asks.Booked, asks.Stay, Assert.Single(asks.Facts)));

        DateOnly today = asks.Today;
        Channex.Assign(t, "stay-1");
        await Announce("message_thread_booking_assigned", p, new { message_thread_id = t, booking_id = "stay-1" });
        Channex.Sell(p, "stay-1", today.AddDays(1), today.AddDays(3), ota: "Airbnb");
        await _api.Read();
        ThreadHouseDto booked = await Read();
        Assert.Equal((true, BookingStatus.Confirmed, 2), (booked.Booked, booked.Stay!.Status, booked.Facts.Count));

        // On the last day they are still there; a day later, or after they cancelled, they are told no code.
        DateTimeOffset now = Now;
        _api.Time.Now = now.AddDays(3);
        Assert.True((await Read()).Booked);
        _api.Time.Now = now.AddDays(4);
        Assert.Single((await Read()).Facts);
        _api.Time.Now = now;
        foreach (BookingStatus status in (BookingStatus[])[BookingStatus.Cancelled, BookingStatus.Tentative])
        {
            await _api.Do<RealEstateDbContext>(db => db.Bookings.ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, status)));
            Assert.Single((await Read()).Facts);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await _service.GetAsync($"{Threads}/other/house")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _c.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Only_the_signed_in_owner_can_write_or_open_a_file()
    {
        (_, string p) = await Linked();
        string t = Channex.Talk(p, "Grace");
        await Announce("message", p, new { message_thread_id = t });

        string write = $"/api/v1/message-threads/{t}/messages", file = $"/api/v1/message-threads/{t}/file?path=";
        Assert.Equal(HttpStatusCode.Unauthorized, (await _service.Post(write, new WriteInput("Hi"))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _service.Post($"{Threads}/{t}/messages", new WriteInput("Hi"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("else").Post(write, new WriteInput("Hi"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("else").GetAsync(file + "attachments/photo-1")).StatusCode);
        Assert.Empty(await Stays("id=" + t, _api.As("else")));
        Assert.Equal(HttpStatusCode.Forbidden, (await _c.GetAsync(Threads + "/news")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.CreateClient().GetAsync($"{Threads}/{t}/messages")).StatusCode);
        Assert.Empty(Channex.Said[t]);

        WriteResult sent = await (await _c.Post(write, new WriteInput(" See https://maps.test, or call +30 210 0000000. "))).Read<WriteResult>();
        JsonObject said = Assert.Single(Channex.Said[t]);
        Assert.Equal((WriteOutcome.Sent, said["id"]!.GetValue<string>()), (sent.Outcome, sent.MessageId));
        Assert.Equal("See https://maps.test, or call +30 210 0000000.", said["attributes"]!["message"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.Post(write, new WriteInput(" "))).StatusCode);

        HttpResponseMessage photo = await _c.GetAsync(file + "attachments/photo-1");
        Assert.Equal(("image/png", 3), (photo.Content.Headers.ContentType!.MediaType, (await photo.Content.ReadAsByteArrayAsync()).Length));
        int calls = Channex.Calls.Count;
        foreach (string path in (string[])["properties", "attachments/../bookings", "https://elsewhere.test/a", "//elsewhere.test/a", "attachments/a?b=c", "attachments/%2e%2e/bookings"])
        {
            Assert.Equal(HttpStatusCode.NotFound, (await _c.GetAsync(file + Uri.EscapeDataString(path))).StatusCode);
        }
        Assert.Equal(calls, Channex.Calls.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, WriteOutcome.Unknown)]
    [InlineData(HttpStatusCode.UnprocessableEntity, WriteOutcome.NotSent)]
    [InlineData(HttpStatusCode.Forbidden, WriteOutcome.NotSent)]
    [InlineData(HttpStatusCode.TooManyRequests, WriteOutcome.NotSent)]
    public async Task A_failed_message_says_whether_it_may_have_arrived_and_goes_out_once(HttpStatusCode status, WriteOutcome outcome)
    {
        (_, string p) = await Linked();
        string t = Channex.Talk(p, "Grace");
        await Announce("message", p, new { message_thread_id = t });
        Channex.Fail = call => call.StartsWith("POST message_threads", StringComparison.Ordinal) ? StandInChannex.Answer(status) : null;
        WriteResult r = await (await _c.Post($"/api/v1/message-threads/{t}/messages", new WriteInput("Hi"))).Read<WriteResult>();
        Assert.Equal(outcome, r.Outcome);
        Assert.Single(Channex.Calls, c => c.StartsWith("POST message_threads", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Messages_that_fail_never_hold_back_a_sold_night(HttpStatusCode status)
    {
        (Guid house, string p) = await Linked();
        string t = Channex.Talk(p, "Grace");
        await Announce("message", p, new { message_thread_id = t });
        Channex.Fail = call => call.Contains("message_threads", StringComparison.Ordinal) ? StandInChannex.Answer(status) : null;
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _service.GetAsync($"{Threads}/{t}")).StatusCode);
            _api.Time.Now += TimeSpan.FromSeconds(1);
        }
        ThreadNews n = Assert.Single(await News());
        await Take(n, ok: false);
        Assert.Empty(await News());

        await _c.Post($"/api/v1/houses/{house}/bookings", new BookingInput("Ada", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 3), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, null));
        await _api.Send();
        Assert.Equal(0, Channex.Free[(p, new DateOnly(2026, 4, 1))]);

        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromHours(1);
        Assert.Single(await News());
        (await _service.GetAsync($"{Threads}/{t}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_deleted_house_takes_its_conversations_with_it()
    {
        (Guid house, string p) = await Linked();
        string t = Channex.Talk(p, "Grace");
        await Announce("message", p, new { message_thread_id = t });
        await TakeAll();
        await _c.DeleteAsync($"/api/v1/houses/{house}/channel");
        await _api.Round();
        (await _c.DeleteAsync($"/api/v1/houses/{house}")).EnsureSuccessStatusCode();

        ThreadNews n = Assert.Single(await News());
        Assert.True(n.Gone);
        Assert.Null(n.OwnerId);
        Assert.Equal(HttpStatusCode.NotFound, (await _service.GetAsync($"{Threads}/{t}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _c.Post($"/api/v1/message-threads/{t}/messages", new WriteInput("Hi"))).StatusCode);
        await Take(n);
        (await _service.PostAsync(Threads + "/news/again", null)).EnsureSuccessStatusCode();
        Assert.Empty(await News());
    }

    [Fact]
    public async Task While_messages_are_off_the_service_hears_that_nothing_is_new()
    {
        var off = new ChannelApi(false, ("Messages", "false"));
        await off.InitializeAsync();
        try
        {
            using HttpClient c = off.CreateClient();
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(Threads + "/news")).StatusCode);
            c.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Messages);
            Assert.Empty(await (await c.GetAsync(Threads + "/news")).Read<List<ThreadNews>>());
            Assert.Empty(off.Channex.Calls);
        }
        finally
        {
            await ((IAsyncLifetime)off).DisposeAsync();
        }
    }

    [Fact]
    public async Task Without_Channex_nothing_is_asked()
    {
        var off = new ChannelApi();
        await off.InitializeAsync();
        try
        {
            using HttpClient c = off.CreateClient();
            c.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Messages);
            Assert.Empty(await (await c.GetAsync(Threads + "/news")).Read<List<ThreadNews>>());
            Assert.False((await (await off.As("host").GetAsync("/api/v1/message-threads/status")).Read<MessagesStatusDto>()).On);
            await off.Do<ChannelMessages>(async m => Assert.False(await m.RunAsync(CancellationToken.None)));
            Assert.Empty(off.Channex.Calls);
        }
        finally
        {
            await ((IAsyncLifetime)off).DisposeAsync();
        }
    }
}
