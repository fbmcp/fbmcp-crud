// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Leaving;
using Fbmcp.Crud.RealEstate.Api.Messages;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>People who close their account, guests whose details are deleted, and the copy of everything about a user.</summary>
#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class LeavingTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private static readonly DateOnly Today = new(2026, 3, 15);
    private readonly ChannelApi _api = new(false, ("Messages", "true"), ("Reviews", "true"));
    private HttpClient _c = null!;

    private StandInChannex Channex => _api.Channex;

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _c = _api.As("host");
    }

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private async Task<(Guid Id, string Property)> Linked(string name, HttpClient? owner = null, string? account = null)
    {
        HttpClient c = owner ?? _c;
        HouseDto h = await (await c.Post("/api/v1/houses", new HouseInput(
            name, "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null,
            City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens",
            ContactEmail: "host@example.test", ContactPhone: "+30 210 0000000"))).Read<HouseDto>();
        (await c.PostAsync($"/api/v1/houses/{h.Id}/channel", null)).EnsureSuccessStatusCode();
        await _api.Round();
        (await c.PostAsync($"/api/v1/houses/{h.Id}/channel/link", null)).EnsureSuccessStatusCode();
        string property = "";
        await _api.Db(async db => property = (await db.Channels.FirstAsync(x => x.HouseId == h.Id)).PropertyId!);
        if (account is null)
        {
            Channex.Link("AirBNB", active: true, "Payout Amount", property);
        }
        else
        {
            Channex.Accounts[account]["attributes"]!["properties"]!.AsArray().Add(property);
        }
        await _api.Round();
        return (h.Id, property);
    }

    private async Task<string?> Forget(string user)
    {
        string? waits = null;
        await _api.Do<IForgetsPeople>(async l => waits = await l.ForgetAsync(user, CancellationToken.None));
        return waits;
    }

    private async Task Leftovers()
    {
        bool more = true;
        for (int i = 0; more; i++)
        {
            Assert.True(i < 50, "It removes for ever.");
            await _api.Do<ChannelLeftovers>(async l => more = await l.RunAsync(CancellationToken.None));
        }
    }

    /// <summary>The tables in which <paramref name="text"/> is, in any column.</summary>
    private async Task<List<string>> Found(string text)
    {
        List<string> found = [];
        await _api.Db(async db =>
        {
            foreach (string table in await db.Database.SqlQuery<string>($"SELECT table_name::text AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'").ToListAsync())
            {
#pragma warning disable EF1002 // The name comes from the database's own list.
                if (await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM \"{table}\" t WHERE strpos(t::text, {{0}}) > 0", text).SingleAsync() > 0)
#pragma warning restore EF1002
                {
                    found.Add(table);
                }
            }
        });
        return found;
    }

    private static async Task<List<(string Part, JsonElement Row)>> Copy(HttpClient c)
    {
        using HttpResponseMessage r = await c.PostAsync("/api/v1/own-data", null);
        Assert.Equal((HttpStatusCode.OK, "application/x-ndjson"), (r.StatusCode, r.Content.Headers.ContentType?.MediaType));
        return [.. (await r.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)
            .Select(e => (e.GetProperty("part").GetString()!, e.GetProperty("row")))];
    }

    private async Task<IReadOnlyList<BookingDto>> Bookings(Guid house, HttpClient? c = null) => await (await (c ?? _c).GetAsync($"/api/v1/houses/{house}/bookings?pageSize=500")).Items<BookingDto>();

    [Fact]
    public async Task An_owner_who_leaves_is_gone_here_and_at_the_channel_manager_but_first_no_platform_can_sell_the_house()
    {
        HttpClient other = _api.As("other");
        (Guid house, string property) = await Linked("Seaside flat");
        (Guid kept, string keptProperty) = await Linked("Kept house", other);
        Channex.Sell(property, "b1", Today.AddDays(3), Today.AddDays(6));
        Channex.Sell(keptProperty, "b2", Today.AddDays(3), Today.AddDays(6));
        await _api.Read();
        await _api.Db(db => db.ThreadChangedAsync("t1", house, "b1", null, CancellationToken.None));
        await _api.HelpAsync("host", "helper", HouseRole.Cleaner, house);
        // The one who leaves also helps someone else, and left traces there.
        await _api.HelpAsync("other", "host", HouseRole.Coordinator, kept, codes: true);
        CodeDto code = await (await other.Post($"/api/v1/codes/{kept}", new CodeInput("Front door", "4711#"))).Read<CodeDto>();
        (await _c.PostAsync($"/api/v1/assigned/codes/{code.Id}/view", null)).Dispose();
        (await _c.Post($"/api/v1/assigned/houses/{kept}/problems", new ProblemInput("Broken lamp", null, false))).Dispose();
        Assert.NotEmpty(await Found("user-host"));
        string before = JsonSerializer.Serialize(await Bookings(kept, other));

        Assert.Contains("still have to close", await Forget("user-host"), StringComparison.Ordinal);
        Assert.Single(await Bookings(house));
        Assert.Contains("still have to close", await Forget("user-host"), StringComparison.Ordinal);

        await _api.Send();
        Assert.All(Channex.Free.Where(f => f.Key.Property == property && f.Key.Night >= Today), f => Assert.Equal(0, f.Value));
        Assert.Contains("removed there", await Forget("user-host"), StringComparison.Ordinal);
        Assert.Equal(["channel_leftovers"], await Found("user-host"));

        await Leftovers();
        Assert.Null(await Forget("user-host"));
        Assert.Empty(await Found("user-host"));
        Assert.Empty(await Found(house.ToString()).ContinueWith(t => t.Result.Where(x => x != "message_threads").ToList(), TaskScheduler.Default));
        Assert.Equal([keptProperty], Channex.Properties.Keys);
        Assert.Single(Channex.Accounts);
        Assert.Single(Channex.Groups);
        int delete = Channex.Calls.FindIndex(c => c == $"DELETE properties/{property}");
        Assert.True(Channex.Calls.FindIndex(c => c.StartsWith("DELETE channels/", StringComparison.Ordinal)) < delete);
        Assert.True(Channex.Calls.FindIndex(c => c.StartsWith("DELETE groups/", StringComparison.Ordinal)) > delete);
        await _api.Db(async db =>
        {
            MessageThread t = await db.MessageThreads.SingleAsync(x => x.Id == "t1");
            Assert.True(t.Gone && t.Version > t.TakenVersion && t.BookingExternalId is null);
            Assert.Equal("deleted", (await db.Maintenance.SingleAsync(m => m.HouseId == kept)).CreatedBy);
        });
        Assert.Equal(before, JsonSerializer.Serialize(await Bookings(kept, other)));
        Assert.Empty(await Forget("user-nobody") ?? "");
    }

    [Fact]
    public async Task A_house_that_is_deleted_goes_at_the_channel_manager_and_an_account_that_sells_another_one_stays()
    {
        (Guid first, string firstProperty) = await Linked("First");
        string account = Channex.Accounts.Keys.Single();
        (_, string second) = await Linked("Second", account: account);
        (await _c.DeleteAsync($"/api/v1/houses/{first}/channel")).EnsureSuccessStatusCode();
        await _api.Send();
        Assert.Equal(HttpStatusCode.NoContent, (await _c.DeleteAsync($"/api/v1/houses/{first}")).StatusCode);
        await Leftovers();
        Assert.Equal([second], Channex.Properties.Keys);
        Assert.Equal([account], Channex.Accounts.Keys);
        Assert.DoesNotContain(Channex.Calls, c => c.EndsWith("/deactivate", StringComparison.Ordinal));
        Assert.Contains($"DELETE properties/{firstProperty}", Channex.Calls);
    }

    [Fact]
    public async Task What_the_channel_manager_cannot_remove_now_is_tried_again_and_nothing_is_lost()
    {
        await Linked("Seaside flat");
        await Forget("user-host");
        await _api.Send();
        Channex.Fail = call => call.StartsWith("DELETE", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.ServiceUnavailable) : null;
        await Forget("user-host");
        await Leftovers();
        Assert.NotNull(await Forget("user-host"));
        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromHours(1);
        await Leftovers();
        Assert.Null(await Forget("user-host"));
        Assert.Empty(Channex.Properties);
    }

    [Fact]
    public async Task After_a_backup_was_brought_back_a_house_that_the_channel_manager_no_longer_has_does_not_stop_it()
    {
        (_, string property) = await Linked("Seaside flat");
        Channex.Properties.Remove(property);
        Channex.Members.Clear();
        Channex.RoomTypes.Clear();
        Channex.Fail = call => call is "POST availability" ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
        Assert.NotNull(await Forget("user-host"));
        await _api.Send();
        await Forget("user-host");
        await Leftovers();
        Assert.Null(await Forget("user-host"));
        Assert.Empty(await Found("user-host"));
    }

    [Fact]
    public async Task A_deleted_guest_does_not_come_back_whatever_the_platform_sends_later()
    {
        (Guid house, string property) = await Linked("Seaside flat");
        string first = Channex.Sell(property, "b1", Today.AddDays(-9), Today.AddDays(-5));
        Assert.NotEmpty(first);
        await _api.Read();
        string review = Channex.Review(property, "Grace loved it", _api.Time.Now.AddDays(-4), booking: "b1");
        await _api.Do<ChannelReviews>(r => r.RunAsync(CancellationToken.None));
        await _api.Db(db => db.ThreadChangedAsync("t1", house, "b1", "1", CancellationToken.None));
        BookingDto b = Assert.Single(await Bookings(house));
        string stay = $"/api/v1/houses/{house}/bookings/{b.Id}";

        GuestCopyDto copy = await (await _c.GetAsync(stay + "/person")).Read<GuestCopyDto>();
        GuestStayDto s = Assert.Single(copy.Stays);
        Assert.Equal(("Grace Hopper", "guest@platform.test", "+30 1", "Rb1", "Late arrival"), (s.Name, s.Email, s.Phone, s.ReservationCode, s.PlatformNotes));
        Assert.Equal("Grace loved it", Assert.Single(s.Reviews).Text);

        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("other").GetAsync(stay + "/person")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("other").DeleteAsync(stay + "/person")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _c.DeleteAsync(stay + "/person")).StatusCode);

        async Task NothingIsKnown()
        {
            BookingDto now = Assert.Single(await Bookings(house));
            Assert.Equal((b.Id, "Guest", true, null, null, b.GrossAmount), (now.Id, now.GuestName, now.Forgotten, now.ReservationCode, now.Notes, now.GrossAmount));
            await _api.Db(async db =>
            {
                Booking row = await db.Bookings.SingleAsync();
                Assert.True(row is { GuestName: null, GuestEmail: null, GuestPhone: null, ReservationCode: null, PlatformNotes: null });
                Assert.Empty(await db.PersonMarks.ToListAsync());
                Assert.Single(await db.People.ToListAsync());
                Review r = await db.Reviews.SingleAsync(x => x.Id == review);
                Assert.True(r is { Forgotten: true, GuestName: null, Text: null, English: null, Score: not null });
                Assert.Empty(await db.ReviewMentions.Where(m => m.Quote != null).ToListAsync());
                Assert.All(await db.MessageThreads.ToListAsync(), t => Assert.True(t.Gone && t.BookingExternalId is null or "b1"));
            });
        }

        await NothingIsKnown();
        // The platform changes the booking, tells the review again and writes in the old conversation and a new one.
        Channex.Sell(property, "b1", Today.AddDays(-9), Today.AddDays(-5), status: "modified");
        await _api.Read();
        await _api.Db(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsNextAt, (DateTimeOffset?)null)));
        await _api.Db(db => db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, (DateTimeOffset?)null)));
        await _api.Do<ChannelReviews>(r => r.RunAsync(CancellationToken.None));
        await _api.Db(db => db.ThreadChangedAsync("t1", house, "b1", "2", CancellationToken.None));
        await _api.Db(db => db.ThreadChangedAsync("t2", house, "b1", "1", CancellationToken.None));
        await NothingIsKnown();
        Assert.Equal(0, Channex.Waiting);

        // Nobody writes a note about them either, not even past the program.
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Put(stay, new BookingInput("Guest", b.CheckIn, b.CheckOut, 2, b.Channel, 0, 0, BookingStatus.Confirmed, "It was Grace"))).StatusCode);
        await _api.Db(db => db.Bookings.ExecuteUpdateAsync(u => u.SetProperty(x => x.Source, "Airbnb").SetProperty(x => x.ForgottenAt, (DateTimeOffset?)null)));
        await NothingIsKnown();
        Assert.Empty(await (await _c.GetAsync("/api/v1/people")).Read<List<PersonDto>>());
    }

    [Fact]
    public async Task A_guest_is_deleted_out_of_all_stays_but_not_before_the_last_one_is_over()
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", new HouseInput("Flat", "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null, Currency: "EUR"))).Read<HouseDto>();
        string bookings = $"/api/v1/houses/{h.Id}/bookings", lets = $"/api/v1/houses/{h.Id}/tenancies";
        var contact = new StayContactInput("ada@guest.test", "+447700900123");
        BookingInput Stay(int from, string guest = "Ada Lovelace", StayContactInput? c = null) =>
            new(guest, Today.AddDays(from), Today.AddDays(from + 3), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, "Likes tea", c ?? contact);
        BookingDto old = await (await _c.Post(bookings, Stay(-60))).Read<BookingDto>();
        BookingDto next = await (await _c.Post(bookings, Stay(50))).Read<BookingDto>();
        BookingDto someone = await (await _c.Post(bookings, Stay(-30, "Bob Stone", new("bob@guest.test")))).Read<BookingDto>();
        TenancyDto let = await (await _c.Post(lets, new TenancyInput("Ada Lovelace", Today, Today.AddDays(40), 900m, 900m, 1, "Quiet", contact))).Read<TenancyDto>();
        (await _c.Post($"{lets}/{let.Id}/rents", new RentPaidInput(let.Rents[0].DueOn))).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Conflict, (await _c.DeleteAsync($"{bookings}/{old.Id}/person")).StatusCode);
        (await _c.DeleteAsync($"{bookings}/{next.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await _c.DeleteAsync($"{bookings}/{old.Id}/person")).StatusCode);
        _api.Time.Now += TimeSpan.FromDays(60);
        GuestCopyDto copy = await (await _c.GetAsync($"{lets}/{let.Id}/person")).Read<GuestCopyDto>();
        Assert.Equal([StayKind.Tenancy, StayKind.Booking], copy.Stays.Select(s => s.Kind));
        Assert.Contains("Ada Lovelace", Assert.Single(copy.Stays[0].Payments).Description, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await _c.DeleteAsync($"{bookings}/{old.Id}/person")).StatusCode);

        IReadOnlyList<BookingDto> left = await Bookings(h.Id);
        Assert.Equal([("Bob Stone", false), ("Guest", true)], left.Select(b => (b.GuestName, b.Forgotten)));
        TenancyDto t = Assert.Single(await (await _c.GetAsync(lets)).Read<List<TenancyDto>>());
        Assert.Equal(("Tenant", true, null, 900m), (t.TenantName, t.Forgotten, t.Notes, t.MonthlyRent));
        Assert.NotNull(t.Rents[0].PaidOn);
        LedgerDto rent = Assert.Single(await (await _c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Items<LedgerDto>());
        Assert.Equal((900m, null), (rent.Amount, rent.Description));
        // The two stays do not show any more that they were one person's.
        Assert.Empty((await (await _c.GetAsync($"{bookings}/{old.Id}/contact")).Read<StayContactDto>()).OtherStays);
        // What is not about the person can still change.
        Assert.Equal(HttpStatusCode.OK, (await _c.Put($"{lets}/{t.Id}", new TenancyInput("Tenant", t.StartsOn, t.EndsOn, 950m, 900m, 1, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Put($"{lets}/{t.Id}", new TenancyInput("Ada Lovelace", t.StartsOn, t.EndsOn, 950m, 900m, 1, null))).StatusCode);
        Assert.Equal("Bob Stone", (await Bookings(h.Id)).Single(b => b.Id == someone.Id).GuestName);
    }

    [Fact]
    public async Task Details_whose_time_is_over_are_deleted_and_the_money_stays()
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", new HouseInput("Flat", "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null, Currency: "EUR"))).Read<HouseDto>();
        async Task Book(int from) => (await _c.Post($"/api/v1/houses/{h.Id}/bookings", new BookingInput(
            "Ada Lovelace", Today.AddDays(from), Today.AddDays(from + 3), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, null, new("ada@guest.test")))).EnsureSuccessStatusCode();
        await Book(-1100);
        await Book(-1090);
        async Task Let(int from, int to) => (await _c.Post($"/api/v1/houses/{h.Id}/tenancies", new TenancyInput("Tom Tenant", Today.AddDays(from), Today.AddDays(to), 900m, null, 1, null))).EnsureSuccessStatusCode();
        await Let(-2700, -2600);
        await Let(-2599, -2500);

        await _api.Do<IDeletesOld>(k => k.RunAsync(CancellationToken.None));
        Assert.Equal([("Ada Lovelace", false, 500m), ("Guest", true, 500m)], (await Bookings(h.Id)).Select(b => (b.GuestName, b.Forgotten, b.GrossAmount)));
        Assert.Equal([false, true], (await (await _c.GetAsync($"/api/v1/houses/{h.Id}/tenancies")).Read<List<TenancyDto>>()).OrderByDescending(t => t.StartsOn).Select(t => t.Forgotten));
        IReadOnlyList<KeepingPeriod> periods = await (await _c.GetAsync("/api/v1/keeping-periods")).Read<IReadOnlyList<KeepingPeriod>>();
        Assert.Equal([new("guests", 1095), new("tenants", 2555), new("codeViews", 365), new("supportVisits", 365)], periods);
    }

    [Fact]
    public async Task The_copy_has_everything_of_an_owner_and_only_what_is_about_themselves_of_a_helper()
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", new HouseInput("Flat", "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null, Currency: "EUR"))).Read<HouseDto>();
        (await _c.Post($"/api/v1/houses/{h.Id}/bookings", new BookingInput("Ada Lovelace", Today, Today.AddDays(3), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, "Likes tea"))).EnsureSuccessStatusCode();
        CodeDto code = await (await _c.Post($"/api/v1/codes/{h.Id}", new CodeInput("Front door", "4711#"))).Read<CodeDto>();
        await _api.HelpAsync("host", "helper", HouseRole.Coordinator, h.Id, contacts: true, codes: true);
        HttpClient helper = _api.As("helper", "member");
        (await helper.PostAsync($"/api/v1/assigned/codes/{code.Id}/view", null)).Dispose();
        (await helper.Post($"/api/v1/assigned/houses/{h.Id}/problems", new ProblemInput("Broken lamp", null, false))).Dispose();

        List<(string Part, JsonElement Row)> mine = await Copy(_c);
        JsonElement booking = mine.Single(r => r.Part == "Bookings").Row;
        Assert.Equal(("Ada Lovelace", "Flat", "Likes tea"), (booking.GetProperty("guestName").GetString(), booking.GetProperty("house").GetString(), booking.GetProperty("notes").GetString()));
        Assert.Equal("4711#", mine.Single(r => r.Part == "Codes").Row.GetProperty("code").GetString());
        Assert.Equal(mine.Select(r => r.Part).Distinct().Count(), mine.Select(r => r.Part).Aggregate(new List<string>(), (a, p) => { if (a.LastOrDefault() != p) { a.Add(p); } return a; }).Count);

        List<(string Part, JsonElement Row)> theirs = await Copy(helper);
        Assert.Contains("Houses you help with", theirs.Select(r => r.Part));
        Assert.Contains("Maintenance you added", theirs.Select(r => r.Part));
        string all = string.Concat(theirs.Select(r => r.Row.GetRawText()));
        Assert.DoesNotContain("Ada", all, StringComparison.Ordinal);
        Assert.DoesNotContain("4711", all, StringComparison.Ordinal);
        Assert.Empty(await Copy(_api.As("stranger")));

        using HttpClient mcp = _api.As("host");
        mcp.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.HousesMcp);
        Assert.Equal(HttpStatusCode.Forbidden, (await mcp.PostAsync("/api/v1/own-data", null)).StatusCode);
    }

    [Fact]
    public async Task Every_table_is_in_the_copy_or_left_out_for_a_reason() =>
        await _api.Db(db =>
        {
            Assert.Empty(HousesOwnData.All.Undecided(db.Model));
            return Task.CompletedTask;
        });
}
