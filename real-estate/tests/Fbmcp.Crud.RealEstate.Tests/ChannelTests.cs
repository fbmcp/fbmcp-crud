// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using System.Net;

using System.Text.Json.Nodes;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>The API with a stand-in Channex. The rounds run when a test says so, unless <paramref name="worker"/>.</summary>
internal sealed class ChannelApi(bool worker = false, params (string Key, string Value)[] settings) : ApiFactory
{
    public const string Secret = "a-stand-in-webhook-secret-of-40-letters!";

    private StandInChannex? _channex;

    public StandInChannex Channex { get => _channex ??= new StandInChannex(Time); init => _channex = value; }

    public StandInModel Model { get; } = new();

    /// <summary>The addresses in the settings are asked, not <see cref="Model"/>.</summary>
    public bool RealModel { get; init; }

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Channex:ApiKey", StandInChannex.Key);
        builder.UseSetting("Channex:WebhookSecret", Secret);
        // A test that is about them switches them on.
        builder.UseSetting("Channex:Reviews", "false");
        builder.UseSetting("Channex:Messages", "false");
        // The clock stands still, so a minute's calls must be enough for a whole test.
        foreach (string limit in (string[])["BookingCallsPerMinute", "BookingCallsPerHour", "CallsPerMinute", "CallsPerDay"])
        {
            builder.UseSetting("Channex:" + limit, "100000");
        }
        foreach ((string key, string value) in settings)
        {
            builder.UseSetting(key.Contains(':', StringComparison.Ordinal) ? key : "Channex:" + key, value);
        }
        builder.ConfigureServices(s =>
        {
            s.AddHttpClient<ChannexClient>().ConfigurePrimaryHttpMessageHandler(() => Channex).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            if (!RealModel)
            {
                s.AddHttpClient<ReviewModel>().ConfigurePrimaryHttpMessageHandler(() => Model).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            }
            if (!worker)
            {
                s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ChannelWorker)));
                // Only where a model is set. Beside a test that does its work step by step, it would take some of it.
                if (s.SingleOrDefault(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ReviewWorker)) is { } reviews)
                {
                    s.Remove(reviews);
                }
            }
        });
    }

    /// <summary>What the worker's loops do, one after another and with nothing left to wait for.</summary>
    public async Task Round()
    {
        await Do<RealEstateDbContext>(async db =>
        {
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.AccountsNextAt, (DateTimeOffset?)null)
                .SetProperty(p => p.RequestsNextAt, (DateTimeOffset?)null).SetProperty(p => p.RequestsFullAt, (DateTimeOffset?)null));
        });
        await Read();
        await Do<ChannelUpkeep>(async u =>
        {
            await u.AccountsAsync(CancellationToken.None);
            await u.RequestsAsync(CancellationToken.None);
            await u.DailyAsync(CancellationToken.None);
        });
        await Read();
        await Send();
        await Read();
    }

    /// <summary>Reads all bookings now, unless a wait forbids it.</summary>
    public async Task Read()
    {
        await Do<RealEstateDbContext>(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.BookingsAskedAt, Time.Now)));
        await Do<ChannelReader>(r => r.RunAsync(CancellationToken.None));
    }

    /// <summary>Sends for every house that can be sent for now. Returns how many times.</summary>
    public async Task<int> Send()
    {
        int n = 0;
        bool more = true;
        while (more)
        {
            await Do<ChannelSender>(async s => more = await s.SendNextAsync(CancellationToken.None));
            n += more ? 1 : 0;
            Assert.True(n < 1000, "It sends for ever.");
        }
        return n;
    }

    /// <summary>Whether something could be sent now.</summary>
    public async Task<bool> HasWork()
    {
        Guid? house = null;
        await Do<ChannelClaims>(async c =>
        {
            house = await c.TakeAsync(CancellationToken.None);
            if (house is { } h)
            {
                await c.FreeAsync(h);
            }
        });
        return house is not null;
    }

    /// <summary>What the service does by itself, or the whole database.</summary>
    public async Task Do<T>(Func<T, Task> what)
        where T : notnull
    {
        if (what is Func<RealEstateDbContext, Task> all)
        {
            await Db(all);
            return;
        }
        await using AsyncServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateWorkerScope();
        await what(scope.ServiceProvider.GetRequiredService<T>());
    }
}

#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class ChannelTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private static readonly DateOnly Today = new(2026, 3, 15);

    private readonly ChannelApi _api = new();
    private HttpClient _c = null!;

    private StandInChannex Channex => _api.Channex;

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _c = _api.As("host");
    }

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private static HouseInput House(string name = "Seaside flat") => new(
        name, "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null,
        City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens",
        ContactEmail: "host@example.test", ContactPhone: "+30 210 0000000");

    private static BookingInput Stay(DateOnly from, DateOnly to, BookingStatus status = BookingStatus.Confirmed, BookingChannel channel = BookingChannel.Direct) =>
        new("Ada", from, to, 2, channel, 500m, 0m, status, "Ground floor");

    private static DateOnly D(int days) => Today.AddDays(days);

    /// <summary>A house that is on the platforms, and its id there.</summary>
    private async Task<(Guid Id, string Property)> Connected(string name = "Seaside flat")
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", House(name))).Read<HouseDto>();
        await (await _c.PostAsync($"/api/v1/houses/{h.Id}/channel", null)).Read<ChannelStatusDto>();
        await _api.Round();
        string property = Channex.Properties.Single(p => p.Value["title"]!.GetValue<string>() == name).Key;
        Channex.Calls.Clear();
        return (h.Id, property);
    }

    private async Task<ChannelStatusDto> Status(Guid house) => await (await _c.GetAsync($"/api/v1/houses/{house}/channel")).Read<ChannelStatusDto>();

    private async Task<IReadOnlyList<BookingDto>> Bookings(Guid house) => await (await _c.GetAsync($"/api/v1/houses/{house}/bookings?pageSize=500")).Items<BookingDto>();

    private int Free(string property, int day) => Channex.Free[(property, D(day))];

    [Fact]
    public async Task Connecting_asks_for_what_is_missing_then_sends_everything_in_two_calls()
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", House() with { TimeZone = null, Country = "Atlantis", ContactPhone = null })).Read<HouseDto>();
        HttpResponseMessage refused = await _c.PostAsync($"/api/v1/houses/{h.Id}/channel", null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        string why = await refused.Content.ReadAsStringAsync();
        Assert.All(new[] { "timeZone", "country", "contactPhone" }, f => Assert.Contains(f, why, StringComparison.Ordinal));

        await (await _c.Put($"/api/v1/houses/{h.Id}", House())).Read<HouseDto>();
        await (await _c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(D(3), D(5)))).Read<BookingDto>();
        await (await _c.Post($"/api/v1/houses/{h.Id}/tenancies", new TenancyInput("Tenant", D(100), null, 900m, null, 1, null))).Read<TenancyDto>();
        await (await _c.Put($"/api/v1/houses/{h.Id}/prices", new PricesInput(D(10), D(11), NightsOfWeek.All, 199.5m, 3))).Read<List<NightDto>>();
        ChannelStatusDto asked = await (await _c.PostAsync($"/api/v1/houses/{h.Id}/channel", null)).Read<ChannelStatusDto>();
        Assert.Equal(ChannelLinkState.Open, asked.State);
        Assert.False(asked.Live);
        await _api.Round();

        Assert.Equal(["POST properties", "POST room_types", "POST rate_plans", "POST restrictions", "POST availability"], Channex.Calls.Where(c => c.StartsWith("POST", StringComparison.Ordinal)));
        (string p, JsonObject property) = Channex.Properties.Single();
        Assert.Equal(("apartment", "GR", "Europe/Athens"), ((string)property["property_type"]!, (string)property["country"]!, (string)property["timezone"]!));
        Assert.Equal(500, Channex.Free.Count);
        Assert.Equal([1, 0, 0, 1, 1, 0, 0], new[] { 2, 3, 4, 5, 99, 100, 499 }.Select(d => Free(p, d)));
        Assert.Equal(("120.00", 2, false), Channex.Rates[(p, D(0))]);
        Assert.Equal(("199.50", 3, false), Channex.Rates[(p, D(11))]);
        ChannelStatusDto live = await Status(h.Id);
        Assert.True(live is { Live: true, Waiting: false, Error: null, Available: true });
        Assert.False(await _api.HasWork());
    }

    [Fact]
    public async Task Only_the_nights_that_changed_are_sent()
    {
        (Guid h, string p) = await Connected();
        BookingDto b = await (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)))).Read<BookingDto>();
        Assert.True(await _api.HasWork());
        await _api.Round();
        Assert.Equal([1, 0, 0, 1], new[] { 19, 20, 21, 22 }.Select(d => Free(p, d)));
        Assert.DoesNotContain("POST restrictions", Channex.Calls);

        await (await _c.Put($"/api/v1/houses/{h}/bookings/{b.Id}", Stay(D(30), D(31)))).Read<BookingDto>();
        await _api.Round();
        Assert.Equal([1, 1, 0], new[] { 20, 21, 30 }.Select(d => Free(p, d)));

        Assert.Equal(HttpStatusCode.NoContent, (await _c.DeleteAsync($"/api/v1/houses/{h}/bookings/{b.Id}")).StatusCode);
        await _api.Round();
        Assert.Equal(1, Free(p, 30));

        TenancyDto t = await (await _c.Post($"/api/v1/houses/{h}/tenancies", new TenancyInput("Tenant", D(40), D(80), 900m, null, 1, null))).Read<TenancyDto>();
        await _api.Round();
        Assert.Equal([0, 0, 1], new[] { 40, 79, 80 }.Select(d => Free(p, d)));
        await _c.DeleteAsync($"/api/v1/houses/{h}/tenancies/{t.Id}");
        await _api.Round();
        Assert.Equal(1, Free(p, 40));

        await _c.Put($"/api/v1/houses/{h}/prices", new PricesInput(D(50), D(50), NightsOfWeek.All, 0m, null));
        await _c.Put($"/api/v1/houses/{h}", House() with { NightlyRate = 130m });
        await _api.Round();
        Assert.Equal((null, 2, true), Channex.Rates[(p, D(50))]);
        Assert.Equal(("130.00", 2, false), Channex.Rates[(p, D(51))]);
        await _c.Put($"/api/v1/houses/{h}/prices", new PricesInput(D(50), D(50), NightsOfWeek.All, null, null, true));
        await _api.Round();
        Assert.Equal(("130.00", 2, false), Channex.Rates[(p, D(50))]);
    }

    [Fact]
    public async Task A_platforms_booking_comes_in_changes_there_and_is_read_only_here()
    {
        (Guid h, string p) = await Connected();
        Channex.Sell(p, "b1", D(5), D(8));
        await _api.Round();
        BookingDto b = Assert.Single(await Bookings(h));
        Assert.Equal(("Grace Hopper", BookingChannel.Booking, "Booking.com", "Rb1", 3), (b.GuestName, b.Channel, b.Source, b.ReservationCode, b.Guests));
        Assert.Equal((300m, 45m, 255m), (b.GrossAmount, b.Fees, b.NetAmount));
        Assert.Equal(0, Channex.Waiting);
        StayContactDto contact = await (await _c.GetAsync($"/api/v1/houses/{h}/bookings/{b.Id}/contact")).Read<StayContactDto>();
        Assert.Equal(("guest@platform.test", "+30 1", "Late arrival"), (contact.Email, contact.Phone, contact.Message));

        BookingDto noted = await (await _c.Put($"/api/v1/houses/{h}/bookings/{b.Id}", Stay(D(60), D(61), BookingStatus.Cancelled) with { Notes = "Key in the box" })).Read<BookingDto>();
        Assert.Equal(("Key in the box", D(5), BookingStatus.Confirmed, 300m), (noted.Notes, noted.CheckIn, noted.Status, noted.GrossAmount));
        Assert.Equal(HttpStatusCode.Conflict, (await _c.DeleteAsync($"/api/v1/houses/{h}/bookings/{b.Id}")).StatusCode);

        Channex.Sell(p, "b1", D(6), D(9), "modified");
        await _api.Round();
        await _api.Round();
        b = Assert.Single(await Bookings(h));
        Assert.Equal((D(6), D(9), "Key in the box"), (b.CheckIn, b.CheckOut, b.Notes));
        Assert.Equal([1, 0, 0, 0, 1], new[] { 5, 6, 7, 8, 9 }.Select(d => Free(p, d)));

        Channex.Sell(p, "b1", D(6), D(9), "cancelled");
        await _api.Round();
        Assert.Equal(BookingStatus.Cancelled, Assert.Single(await Bookings(h)).Status);
        Assert.Equal([1, 1, 1], new[] { 6, 7, 8 }.Select(d => Free(p, d)));
    }

    [Fact]
    public async Task Airbnbs_amount_is_already_without_its_fee_and_foreign_money_is_not_added_up()
    {
        (Guid h, string p) = await Connected();
        Channex.Sell(p, "a", D(-10), D(-8), ota: "Airbnb", amount: "200.00", commission: "20.00");
        Channex.Sell(p, "b", D(-6), D(-5), currency: "USD", amount: "999.00", commission: "0");
        await _api.Round();
        BookingDto[] all = [.. (await Bookings(h)).Reverse()];
        Assert.Equal((220m, 20m, 200m), (all[0].GrossAmount, all[0].Fees, all[0].NetAmount));
        PortfolioSummary s = await (await _c.GetAsync($"/api/v1/summary?houseId={h}")).Read<PortfolioSummary>();
        Assert.Equal(200m, s.IncomeMonth);
        Assert.Equal(Math.Round(3 / 31d, 4), s.OccupancyMonth);
    }

    [Fact]
    public async Task Freed_nights_that_a_platform_just_sold_never_open_again()
    {
        (Guid h, string p) = await Connected();
        BookingDto b = await (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)))).Read<BookingDto>();
        await _api.Round();
        // The platform sold it before it heard of the booking here; the owner cancels theirs before the sale was read.
        Channex.Sell(p, "x", D(20), D(22));
        await _c.DeleteAsync($"/api/v1/houses/{h}/bookings/{b.Id}");
        bool opened = false;
        Channex.During = _ =>
        {
            opened |= Free(p, 20) == 1;
            return Task.CompletedTask;
        };
        await _api.Round();
        Assert.False(opened);
        Assert.Equal([0, 0], new[] { 20, 21 }.Select(d => Free(p, d)));

        // When the bookings cannot be read, no night opens, but a taken one closes.
        BookingDto c = await (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(30), D(31)))).Read<BookingDto>();
        await _api.Round();
        await _c.DeleteAsync($"/api/v1/houses/{h}/bookings/{c.Id}");
        Channex.Calls.Clear();
        Channex.Fail = call => call.StartsWith("GET", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.BadGateway) : null;
        await _api.Round();
        Assert.DoesNotContain("POST availability", Channex.Calls);
        Assert.Equal(0, Free(p, 30));
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(35), D(36)));
        await _api.Round();
        Assert.Equal([0, 0], new[] { 30, 35 }.Select(d => Free(p, d)));
        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromMinutes(1);
        await _api.Round();
        Assert.Equal([1, 0], new[] { 30, 35 }.Select(d => Free(p, d)));
    }

    [Fact]
    public async Task A_double_booking_is_saved_flagged_and_counted_once()
    {
        (Guid h, string p) = await Connected();
        BookingDto mine = await (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(1), D(3)))).Read<BookingDto>();
        Channex.Sell(p, "x", D(2), D(4));
        await _api.Round();
        Assert.All(await Bookings(h), b => Assert.True(b.DoubleBooked));
        PortfolioSummary s = await (await _c.GetAsync($"/api/v1/summary?houseId={h}")).Read<PortfolioSummary>();
        Assert.Equal(Math.Round(3 / 31d, 4), s.OccupancyMonth);

        // The owner can still edit theirs, but not take more nights.
        BookingInput input = Stay(D(1), D(3)) with { GuestName = "Ada L" };
        Assert.True((await (await _c.Put($"/api/v1/houses/{h}/bookings/{mine.Id}", input)).Read<BookingDto>()).DoubleBooked);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Put($"/api/v1/houses/{h}/bookings/{mine.Id}", input with { CheckOut = D(4) })).StatusCode);
        await _c.Put($"/api/v1/houses/{h}/bookings/{mine.Id}", input with { CheckOut = D(2) });
        Assert.All(await Bookings(h), b => Assert.False(b.DoubleBooked));
    }

    [Fact]
    public async Task A_booking_typed_in_before_becomes_the_platforms_with_its_notes()
    {
        (Guid h, string p) = await Connected();
        BookingDto typed = await (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(5), D(8), channel: BookingChannel.Booking))).Read<BookingDto>();
        Channex.Sell(p, "x", D(5), D(8));
        await _api.Round();
        BookingDto b = Assert.Single(await Bookings(h));
        Assert.Equal((typed.Id, "Ground floor", "Booking.com", false), (b.Id, b.Notes, b.Source, b.DoubleBooked));
    }

    [Fact]
    public async Task A_contact_stays_when_a_platform_gives_none_or_only_stars()
    {
        (Guid h, string p) = await Connected();
        BookingDto typed = await (await _c.Post($"/api/v1/houses/{h}/bookings",
            Stay(D(5), D(8), channel: BookingChannel.Booking) with { Contact = new StayContactInput("own@example.test", "+30 210 0000000") })).Read<BookingDto>();
        async Task<(string?, string?)> Contact()
        {
            StayContactDto c = await (await _c.GetAsync($"/api/v1/houses/{h}/bookings/{typed.Id}/contact")).Read<StayContactDto>();
            return (c.Email, c.Phone);
        }

        Channex.Sell(p, "x", D(5), D(8), change: a => a["customer"] = new JsonObject { ["name"] = "Grace" });
        await _api.Round();
        Assert.Equal(("own@example.test", "+30 210 0000000"), await Contact());
        Channex.Sell(p, "x", D(5), D(8), "modified", change: a => a["customer"]!["phone"] = "+30 210 1111111");
        await _api.Round();
        Assert.Equal(("guest@platform.test", "+30 210 1111111"), await Contact());
        Channex.Sell(p, "x", D(5), D(8), "cancelled", change: a => (a["customer"]!["phone"], a["customer"]!["mail"]) = ("+30 ***", "g***@platform.test"));
        await _api.Round();
        Assert.Equal(("guest@platform.test", "+30 210 1111111"), await Contact());
    }

    [Fact]
    public async Task A_platforms_guest_is_recognised_by_phone_but_never_by_the_platforms_email()
    {
        (Guid h, string p) = await Connected();
        Channex.Sell(p, "x", D(5), D(8), change: a => a["customer"]!["phone"] = "+30 210 1111111");
        Channex.Sell(p, "y", D(15), D(18), change: a => a["customer"]!["phone"] = "+30 2101111111");
        Channex.Sell(p, "z", D(25), D(28), change: a => a["customer"] = new JsonObject { ["name"] = "Grace", ["mail"] = "guest@platform.test" });
        await _api.Round();
        BookingDto[] b = [.. (await Bookings(h)).OrderBy(x => x.CheckIn)];
        async Task<IEnumerable<Guid>> Others(BookingDto x) =>
            (await (await _c.GetAsync($"/api/v1/houses/{h}/bookings/{x.Id}/contact")).Read<StayContactDto>()).OtherStays.Select(s => s.Id);
        Assert.Equal([b[1].Id], await Others(b[0]));
        Assert.Empty(await Others(b[2]));
    }

    [Fact]
    public async Task Versions_that_come_twice_or_late_change_nothing()
    {
        (Guid h, string p) = await Connected();
        Channex.Sell(p, "x", D(5), D(8));
        Channex.Fail = call => call.EndsWith("/ack", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.InternalServerError) : null;
        await _api.Round();
        Assert.Single(await Bookings(h));
        Assert.Equal(1, Channex.Waiting);
        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromSeconds(15);
        await _api.Round();
        Assert.Single(await Bookings(h));
        Channex.Sell(p, "x", D(50), D(58), "modified", late: true);
        await _api.Round();
        Assert.Equal(D(5), Assert.Single(await Bookings(h)).CheckIn);
        Assert.Equal(0, Channex.Waiting);
    }

    [Fact]
    public async Task One_unreadable_or_unknown_booking_does_not_stop_the_others()
    {
        (Guid h, string p) = await Connected();
        (Guid other, string q) = await Connected("Mountain house");
        BookingDto direct = await (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(30), D(31)))).Read<BookingDto>();
        await _api.Round();
        Channex.Sell("someone-elses", "u", D(1), D(2));
        Channex.Sell(p, "bad", D(5), D(8), change: a => a["departure_date"] = "soon");
        for (int i = 0; i < 130; i++)
        {
            Channex.Sell(q, $"m{i}", D(i), D(i + 1));
        }
        Channex.Sell(p, "good", D(20), D(21));
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(40), D(41)));
        await _c.DeleteAsync($"/api/v1/houses/{h}/bookings/{direct.Id}");
        await _api.Round();
        Assert.Equal(130, (await Bookings(other)).Count);
        Assert.Contains(await Bookings(h), b => b.ReservationCode == "Rgood");
        Assert.Equal(2, Channex.Waiting);
        // What is free there is not known: the taken night is closed, the freed one does not open yet.
        Assert.Equal([0, 0], new[] { 30, 40 }.Select(d => Free(p, d)));
        Assert.False(await _api.HasWork());
        ChannelStatusDto s = await Status(h);
        Assert.True(s.Waiting);
        Assert.Contains("departure date", s.Error, StringComparison.Ordinal);
        Assert.Null((await Status(other)).Error);

        // A later version that can be read replaces the broken one, and the house is free of it.
        Channex.Sell(p, "bad", D(5), D(8), "modified");
        await _api.Round();
        _api.Time.Now += TimeSpan.FromMinutes(1);
        await _api.Round();
        Assert.Equal(1, Channex.Waiting);
        Assert.Equal([0, 1, 0], new[] { 5, 30, 40 }.Select(d => Free(p, d)));
        Assert.True(await Status(h) is { Error: null, Waiting: false });
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("broken")]
    [InlineData("warnings")]
    public async Task What_is_not_accepted_is_tried_again(string how)
    {
        (Guid h, string p) = await Connected();
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)));
        Channex.Fail = call => call != "POST availability" ? null : how switch
        {
            "busy" => StandInChannex.Answer(HttpStatusCode.TooManyRequests, retryAfter: 90),
            "broken" => StandInChannex.Answer(HttpStatusCode.ServiceUnavailable),
            _ => StandInChannex.Answer(HttpStatusCode.OK, """{"data":[],"meta":{"message":"Success","warnings":[{"warning":{"date":["is invalid"]}}]}}"""),
        };
        await _api.Round();
        Assert.NotNull((await Status(h)).Error);
        Assert.False(await _api.HasWork());
        Channex.Fail = null;
        if (how == "busy")
        {
            // Neither the wait that was asked for nor a new change makes it call sooner.
            _api.Time.Now += TimeSpan.FromSeconds(80);
            await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(24), D(25)));
            await _api.Round();
            Assert.Equal(1, Free(p, 20));
        }
        _api.Time.Now += TimeSpan.FromSeconds(31);
        Assert.True(await _api.HasWork());
        await _api.Round();
        Assert.Equal(0, Free(p, 20));
        Assert.True(await Status(h) is { Error: null, Waiting: false });
    }

    [Fact]
    public async Task When_Channex_asks_to_slow_down_no_call_goes_out_before_the_wait_ends()
    {
        (Guid h, string p) = await Connected();
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)));
        Channex.Fail = _ => StandInChannex.Answer(HttpStatusCode.TooManyRequests, retryAfter: 90);
        await _api.Round();
        // Channex counts bookings apart from the rest, so each was asked once.
        Assert.Equal(["GET booking_revisions/feed", "GET channels"], Channex.Calls);
        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromSeconds(89);
        Assert.False(await _api.HasWork());
        await _api.Round();
        Assert.Equal(2, Channex.Calls.Count);
        _api.Time.Now += TimeSpan.FromSeconds(1);
        Assert.True(await _api.HasWork());
        await _api.Round();
        Assert.Equal(0, Free(p, 20));
    }

    [Fact]
    public async Task A_refused_acknowledgement_does_not_stop_the_other_houses()
    {
        (Guid h, string p) = await Connected();
        (Guid other, string q) = await Connected("Mountain house");
        string refused = Channex.Sell(p, "x", D(5), D(8));
        Channex.Sell(q, "y", D(5), D(8));
        await _c.Post($"/api/v1/houses/{other}/bookings", Stay(D(20), D(22)));
        Channex.Fail = call => call == $"POST booking_revisions/{refused}/ack" ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
        await _api.Round();
        Assert.Single(await Bookings(h));
        Assert.Equal(2, (await Bookings(other)).Count);
        Assert.Equal(0, Free(q, 20));
        Assert.Equal(1, Channex.Waiting);
    }

    [Fact]
    public async Task A_refused_price_does_not_hold_back_a_taken_night()
    {
        (Guid h, string p) = await Connected();
        await _c.Put($"/api/v1/houses/{h}/prices", new PricesInput(D(20), D(20), NightsOfWeek.All, 150m, null));
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)));
        Channex.Fail = call => call == "POST restrictions" ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
        await _api.Round();
        Assert.Equal(0, Free(p, 20));
        Assert.Contains("422", (await Status(h)).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_made_while_sending_is_sent_next()
    {
        (Guid h, string p) = await Connected();
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)));
        bool once = false;
        Channex.During = async call =>
        {
            if (call == "POST availability" && !once)
            {
                once = true;
                Assert.Equal(HttpStatusCode.Created, (await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(22), D(23)))).StatusCode);
            }
        };
        await _api.Round();
        // The second one is a change of its own: it went out in a call of its own.
        Assert.Equal(2, Channex.Calls.Count(c => c == "POST availability"));
        Assert.Equal([0, 0], new[] { 20, 22 }.Select(d => Free(p, d)));
    }

    [Fact]
    public async Task A_try_that_breaks_off_makes_nothing_twice()
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", House())).Read<HouseDto>();
        await _c.PostAsync($"/api/v1/houses/{h.Id}/channel", null);
        Channex.Fail = call => call == "POST rate_plans" ? StandInChannex.Answer(HttpStatusCode.InternalServerError) : null;
        await _api.Round();
        Assert.False((await Status(h.Id)).Live);
        Channex.Fail = null;
        _api.Time.Now += TimeSpan.FromMinutes(1);
        await _api.Round();
        Assert.True((await Status(h.Id)).Live);
        Assert.Equal((1, 1, 1), (Channex.Properties.Count, Channex.RoomTypes.Count, Channex.RatePlans.Count));
    }

    [Fact]
    public async Task At_most_ten_calls_a_minute_go_out_for_a_house()
    {
        (Guid h, string p) = await Connected();
        for (int i = 0; i < 15; i++)
        {
            await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20 + i), D(21 + i)));
            await _api.Round();
        }
        Assert.Equal(ChannelSender.PerMinute - 1, Channex.Calls.Count(c => c == "POST availability"));
        Assert.False(await _api.HasWork());
        _api.Time.Now += TimeSpan.FromMinutes(1);
        await _api.Round();
        Assert.Equal(0, Free(p, 34));
    }

    [Fact]
    public async Task Everything_is_sent_once_a_day_at_the_houses_own_time()
    {
        (_, string p) = await Connected();
        Channex.Free[(p, D(7))] = 0;
        _api.Time.Now += TimeSpan.FromHours(23);
        await _api.Round();
        Assert.DoesNotContain("POST availability", Channex.Calls);
        _api.Time.Now += TimeSpan.FromHours(1);
        await _api.Round();
        Assert.Equal([1, 1], new[] { 7, 500 }.Select(d => Free(p, d)));
        // Free and taken nights go out together: it needs one call for the nights and one for the prices.
        Assert.Equal((1, 1), (Channex.Calls.Count(c => c == "POST availability"), Channex.Calls.Count(c => c == "POST restrictions")));
    }

    [Fact]
    public async Task Taking_a_house_off_closes_it_and_later_changes_still_arrive()
    {
        (Guid h, string p) = await Connected();
        Assert.Equal(HttpStatusCode.Conflict, (await _c.DeleteAsync($"/api/v1/houses/{h}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.Put($"/api/v1/houses/{h}", House() with { Archived = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.Put($"/api/v1/houses/{h}", House() with { Currency = "USD" })).StatusCode);
        await _c.Put($"/api/v1/houses/{h}", House("New name"));
        Channex.Sell(p, "x", D(5), D(8));
        await _api.Round();
        Assert.Equal("New name", (string)Channex.Properties[p]["title"]!);

        ChannelStatusDto closed = await (await _c.DeleteAsync($"/api/v1/houses/{h}/channel")).Read<ChannelStatusDto>();
        Assert.True(closed is { State: ChannelLinkState.Closed, Waiting: true });
        await _api.Round();
        Assert.All(Channex.Free.Values, n => Assert.Equal(0, n));
        Channex.Sell(p, "x", D(5), D(8), "cancelled");
        await _api.Round();
        Assert.Equal(BookingStatus.Cancelled, Assert.Single(await Bookings(h)).Status);
        Assert.Equal(0, Free(p, 5));

        await _c.PostAsync($"/api/v1/houses/{h}/channel", null);
        await _api.Round();
        Assert.Single(Channex.Properties);
        Assert.Equal(1, Free(p, 5));
        await _c.DeleteAsync($"/api/v1/houses/{h}/channel");
        await _api.Round();
        Assert.Equal(HttpStatusCode.NoContent, (await _c.DeleteAsync($"/api/v1/houses/{h}")).StatusCode);
    }

    [Fact]
    public async Task Another_users_house_is_404()
    {
        (Guid h, string p) = await Connected();
        Channex.Sell(p, "x", D(5), D(8));
        await _api.Round();
        Guid b = Assert.Single(await Bookings(h)).Id;
        HttpClient other = _api.As("stranger");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h}/channel")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/houses/{h}/channel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/houses/{h}/channel")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h}/bookings/{b}/contact")).StatusCode);
        Assert.DoesNotContain("platform.test", await (await _c.GetAsync($"/api/v1/houses/{h}/bookings")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private Task<HttpResponseMessage> LinkPage(Guid house, HttpClient? who = null) => (who ?? _c).PostAsync($"/api/v1/houses/{house}/channel/link", null);

    private async Task<PortfolioSummary> Portfolio() => await (await _c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();

    [Fact]
    public async Task The_status_lists_what_is_missing_before_anything_is_tried()
    {
        HouseDto h = await (await _c.Post("/api/v1/houses", House() with { TimeZone = null })).Read<HouseDto>();
        ChannelStatusDto s = await Status(h.Id);
        Assert.Equal(["timeZone"], s.Missing.Select(m => m.Field));
        Assert.False(s.Ready);
        Assert.Equal(HttpStatusCode.Conflict, (await LinkPage(h.Id)).StatusCode);
    }

    [Fact]
    public async Task Each_owner_links_accounts_in_a_group_of_their_own()
    {
        (Guid h, string p) = await Connected();
        (Guid second, string q) = await Connected("Mountain house");
        ChannelPageDto page = await (await LinkPage(h)).Read<ChannelPageDto>();
        await (await LinkPage(second)).Read<ChannelPageDto>();
        string group = Assert.Single(Channex.Groups).Key;
        Assert.DoesNotContain("host", Channex.Groups[group]["title"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(new HashSet<(string, string)> { (group, p), (group, q) }, Channex.Members);
        Assert.Equal("https://staging.channex.io/auth/exchange", page.Url.GetLeftPart(UriPartial.Path));
        Assert.All(new[] { "app_mode=headless", "channels=ABB,BDC", $"property_id={p}", $"group_id={group}", "oauth_session_key=one-time" },
            x => Assert.Contains(x, page.Url.Query, StringComparison.Ordinal));

        HttpClient other = _api.As("someone-else");
        Assert.Equal(HttpStatusCode.NotFound, (await LinkPage(h, other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/houses/{h}/channel/check", null)).StatusCode);
        HouseDto theirs = await (await other.Post("/api/v1/houses", House("Their flat"))).Read<HouseDto>();
        await other.PostAsync($"/api/v1/houses/{theirs.Id}/channel", null);
        await _api.Round();
        await (await LinkPage(theirs.Id, other)).Read<ChannelPageDto>();
        Assert.Equal(2, Channex.Groups.Count);
        Assert.Single(Channex.Members, m => m.Group != group);
    }

    [Fact]
    public async Task No_night_opens_until_the_bookings_of_the_first_account_are_read()
    {
        (Guid h, string p) = await Connected();
        Assert.Equal(1, Free(p, 30));
        await LinkPage(h);
        await _api.Round();
        Assert.Equal(0, Free(p, 30));
        Assert.False((await Status(h)).Live);

        string account = Channex.Link("BookingCom", active: false, null, p);
        await _api.Round();
        Assert.Equal(ChannelAccountState.Off, Assert.Single((await Status(h)).Accounts).State);
        Assert.DoesNotContain(Channex.Calls, c => c.Contains("load_future", StringComparison.Ordinal));

        Channex.Accounts[account]["attributes"]!["is_active"] = true;
        await _api.Round();
        await _api.Round();
        Assert.Single(Channex.Calls, c => c == $"POST channels/{account}/execute/load_future_reservations");
        Assert.Equal(ChannelAccountState.Reading, Assert.Single((await Status(h)).Accounts).State);
        Assert.Equal(0, Free(p, 30));

        // A stay the account already had, which the owner had typed in here too.
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22), channel: BookingChannel.Booking));
        Channex.Sell(p, "old", D(20), D(22));
        _api.Time.Now += ChannelAccounts.ImportTime;
        await _api.Round();
        BookingDto b = Assert.Single(await Bookings(h));
        Assert.Equal("Booking.com", b.Source);
        Assert.Equal([0, 1], new[] { 20, 30 }.Select(d => Free(p, d)));
        ChannelStatusDto s = await Status(h);
        Assert.True(s.Live);
        Assert.Equal(ChannelAccountState.Selling, Assert.Single(s.Accounts).State);

        // A second account does not close the house again. One that is unlinked is gone.
        await LinkPage(h);
        await _api.Round();
        Assert.Equal(1, Free(p, 30));
        Channex.Accounts.Clear();
        _api.Time.Now += TimeSpan.FromMinutes(1);
        await _api.Round();
        Assert.Empty((await Status(h)).Accounts);
    }

    [Fact]
    public async Task An_Airbnb_account_that_does_not_give_the_payout_is_named_and_read_only_once_it_does()
    {
        (Guid h, string p) = await Connected();
        string account = Channex.Link("AirBNB", active: true, "Total Paid Amount", p);
        await _api.Round();
        Assert.Equal(ChannelAccountState.WrongAmount, Assert.Single((await Status(h)).Accounts).State);
        Assert.True(Assert.Single((await Portfolio()).Houses).ChannelProblem);
        Assert.DoesNotContain(Channex.Calls, c => c.Contains("load_future", StringComparison.Ordinal));
        Channex.Accounts[account]["attributes"]!["settings"]!["booking_amount_settings"] = "Payout Amount";
        await _api.Round();
        Assert.Equal(ChannelAccountState.Selling, Assert.Single((await Status(h)).Accounts).State);
        Assert.False(Assert.Single((await Portfolio()).Houses).ChannelProblem);
    }

    [Fact]
    public async Task A_failed_import_is_tried_again_and_keeps_the_nights_closed()
    {
        (Guid h, string p) = await Connected();
        await LinkPage(h);
        Channex.Link("BookingCom", active: true, null, p);
        Channex.Fail = c => c.Contains("load_future", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
        await _api.Round();
        _api.Time.Now += ChannelAccounts.ImportTime;
        await _api.Round();
        Assert.Equal(0, Free(p, 30));
        Assert.NotNull(Assert.Single((await Status(h)).Accounts).Error);
        Channex.Fail = null;
        await _api.Round();
        _api.Time.Now += ChannelAccounts.ImportTime;
        await _api.Round();
        Assert.Equal(1, Free(p, 30));
        Assert.Null(Assert.Single((await Status(h)).Accounts).Error);
    }

    [Fact]
    public async Task Taken_nights_close_also_when_the_accounts_cannot_be_read()
    {
        (Guid h, string p) = await Connected();
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(20), D(22)));
        Channex.Fail = c => c == "GET channels" ? StandInChannex.Answer(HttpStatusCode.InternalServerError) : null;
        await _api.Round();
        Assert.Equal(0, Free(p, 20));
    }

    private static JsonObject Wish(DateOnly from, DateOnly to, string? booking = null) => new()
    {
        ["bms"] = new JsonObject
        {
            ["arrival_date"] = from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["departure_date"] = to.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["amount"] = "420.50",
            ["currency"] = "EUR",
            ["booking_id"] = booking,
            ["customer"] = new JsonObject { ["name"] = "Ida", ["surname"] = "Lund" },
            ["occupancy"] = new JsonObject { ["adults"] = 2 },
        },
    };

    [Fact]
    public async Task A_guest_who_asks_to_book_is_shown_and_answered()
    {
        (Guid h, string p) = await Connected();
        Channex.Link("AirBNB", active: true, "Payout Amount", p);
        string free = Channex.Ask(p, "reservation_request", Wish(D(20), D(23)), _api.Time.Now);
        string taken = Channex.Ask(p, "reservation_request", Wish(D(40), D(43)), _api.Time.Now);
        Channex.Ask(p, "reservation_request", Wish(D(50), D(53)), _api.Time.Now.AddHours(-25));
        Channex.Ask("someone-elses", "reservation_request", Wish(D(60), D(63)), _api.Time.Now);
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(42), D(44)));
        await _api.Round();

        IReadOnlyList<ChannelRequestDto> waiting = (await Status(h)).Requests;
        Assert.Equal(new HashSet<string> { free, taken }, waiting.Select(r => r.Id).ToHashSet());
        ChannelRequestDto r = waiting.Single(x => x.Id == free);
        Assert.Equal(("Ida Lund", D(20), D(23), 2, 420.50m, "EUR", (string?)null), (r.GuestName, r.CheckIn, r.CheckOut, r.Guests, r.Amount, r.Currency, r.Clash));
        Assert.Equal(_api.Time.Now.AddHours(24), r.AnswerBy);
        Assert.NotNull(waiting.Single(x => x.Id == taken).Clash);
        Assert.Equal(2, Assert.Single((await Portfolio()).Houses).Requests);

        string Url(string id) => $"/api/v1/houses/{h}/channel/requests/{id}/answer";
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As("someone-else").Post(Url(free), new ChannelAnswerInput(true))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post(Url(taken), new ChannelAnswerInput(true))).StatusCode);
        Assert.Empty(Channex.Answers);
        Assert.Equal(HttpStatusCode.NoContent, (await _c.Post(Url(free), new ChannelAnswerInput(true))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _c.Post(Url(taken), new ChannelAnswerInput(false, DeclineReason.DatesNotAvailable, "Sorry, taken."))).StatusCode);
        Assert.Equal("""{"accept":true}""", Channex.Answers[free]);
        Assert.Contains("dates_not_available", Channex.Answers[taken], StringComparison.Ordinal);
        Assert.Contains("Sorry, taken.", Channex.Answers[taken], StringComparison.Ordinal);
        Assert.Empty((await Status(h)).Requests);
    }

    [Fact]
    public async Task A_change_does_not_clash_with_its_own_booking_and_the_first_answer_stays()
    {
        (Guid h, string p) = await Connected();
        Channex.Link("AirBNB", active: true, null, p);
        Channex.Sell(p, "stay", D(20), D(23), ota: "Airbnb");
        string longer = Channex.Ask(p, "alteration_request", Wish(D(20), D(25), "stay"), _api.Time.Now.AddDays(-2));
        string question = Channex.Ask(p, "inquiry", new JsonObject
        {
            ["booking_details"] = new JsonObject { ["guest_name"] = "Bo", ["checkin_date"] = "2026-05-01", ["nights"] = 3, ["currency"] = "EUR" },
        }, _api.Time.Now);
        await _api.Round();
        IReadOnlyList<ChannelRequestDto> waiting = (await Status(h)).Requests;
        Assert.Null(waiting.Single(r => r.Id == longer).Clash);
        Assert.Equal(new DateOnly(2026, 5, 4), waiting.Single(r => r.Id == question).CheckOut);

        string Url(string id) => $"/api/v1/houses/{h}/channel/requests/{id}/answer";
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.Post(Url(question), new ChannelAnswerInput(false))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _c.Post(Url(question), new ChannelAnswerInput(true))).StatusCode);
        Assert.Contains("preapproval", Channex.Answers[question], StringComparison.Ordinal);

        JsonNode payload = Channex.Events[longer]["attributes"]!["payload"]!;
        payload["resolved"] = true;
        payload["resolution"] = "cancelled";
        Assert.Equal(HttpStatusCode.Conflict, (await _c.Post(Url(longer), new ChannelAnswerInput(true))).StatusCode);
        Assert.Empty((await Status(h)).Requests);
    }

    [Fact]
    public async Task The_calendar_of_all_houses_shows_who_holds_each_night()
    {
        (Guid h, string p) = await Connected();
        HouseDto let = await (await _c.Post("/api/v1/houses", House("A let flat") with { RentalMode = RentalMode.LongLet, NightlyRate = null, MonthlyRent = 900m })).Read<HouseDto>();
        await _c.Post($"/api/v1/houses/{let.Id}/tenancies", new TenancyInput("Tenant", D(-30), null, 900m, null, 1, null));
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(5), D(8)));
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(10), D(12), BookingStatus.Cancelled));
        await _c.Post($"/api/v1/houses/{h}/bookings", Stay(D(90), D(95)));
        Channex.Sell(p, "clash", D(7), D(9));
        await _api.Round();
        async Task<HttpResponseMessage> Ask(HttpClient who, int from, int to) => await who.GetAsync($"/api/v1/calendar?from={D(from):yyyy-MM-dd}&to={D(to):yyyy-MM-dd}");

        List<CalendarHouseDto> all = await (await Ask(_c, 0, 30)).Read<List<CalendarHouseDto>>();
        Assert.Equal(["A let flat", "Seaside flat"], all.Select(x => x.Name));
        CalendarStayDto tenant = Assert.Single(all[0].Stays);
        Assert.Equal((StayKind.Tenancy, (DateOnly?)null), (tenant.Kind, tenant.To));
        Assert.Equal([(D(5), true, null), (D(7), true, "Booking.com")], all[1].Stays.Select(s => (s.From, s.DoubleBooked, s.Source)));
        Assert.Equal(2, (await Portfolio()).Houses.Single(x => x.Id == h).DoubleBookings);
        Assert.Empty(await (await Ask(_api.As("someone-else"), 0, 30)).Read<List<CalendarHouseDto>>());
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(_c, 0, 101)).StatusCode);
    }
}

public sealed class ChannelHostTests
{
    [Fact]
    public async Task The_worker_sends_by_itself_and_an_announcement_brings_a_booking_at_once()
    {
        var api = new ChannelApi(worker: true);
        await api.InitializeAsync();
        try
        {
            HttpClient c = api.As("host");
            var house = new HouseInput("Flat", "1 Shore Road", null, PropertyType.Villa, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null,
                City: "Dubai", Country: "uae", Currency: "AED", MaxGuests: 4, TimeZone: "Asia/Dubai", ContactEmail: "h@example.test", ContactPhone: "1");
            HouseDto h = await (await c.Post("/api/v1/houses", house)).Read<HouseDto>();
            await c.PostAsync($"/api/v1/houses/{h.Id}/channel", null);
            await Until(async () => (await (await c.GetAsync($"/api/v1/houses/{h.Id}/channel")).Read<ChannelStatusDto>()).Live);

            // The clock of this test stands still, so the daily look never comes: only the announcement can bring it.
            api.Channex.Sell(api.Channex.Properties.Keys.Single(), "x", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 3));
            HttpClient channex = api.CreateClient();
            channex.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
            Assert.Equal(HttpStatusCode.Unauthorized, (await channex.PostAsync("/api/v1/channel-events", null)).StatusCode);
            channex.DefaultRequestHeaders.Add(ChannelEndpoints.SecretHeader, ChannelApi.Secret);
            Assert.Equal(HttpStatusCode.NoContent, (await channex.PostAsync("/api/v1/channel-events", null)).StatusCode);
            await Until(async () => (await (await c.GetAsync($"/api/v1/houses/{h.Id}/bookings")).Items<BookingDto>()).Count == 1);
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }

    [Fact]
    public async Task Without_a_key_nothing_can_be_connected()
    {
        var api = new ApiFactory();
        await api.InitializeAsync();
        try
        {
            HttpClient c = api.As("host");
            HouseDto h = await (await c.Post("/api/v1/houses", new HouseInput("Flat", null, null, PropertyType.Flat, Tenure.Freehold, 2, null, null,
                RentalMode.ShortLet, 120m, null, null, Currency: "EUR"))).Read<HouseDto>();
            Assert.False((await (await c.GetAsync($"/api/v1/houses/{h.Id}/channel")).Read<ChannelStatusDto>()).Available);
            Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/v1/houses/{h.Id}/channel", null)).StatusCode);
            using HttpClient outside = api.CreateClient();
            outside.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
            Assert.Equal(HttpStatusCode.NotFound, (await outside.PostAsync("/api/v1/channel-events", null)).StatusCode);
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }

    [Theory]
    [InlineData("Channex:BaseUrl", "http://app.channex.io/api/v1")]
    [InlineData("Channex:WebhookSecret", "short")]
    public void Unsafe_settings_are_refused(string key, string value)
    {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection([new(key, value)]).Build();
        Assert.Throws<InvalidOperationException>(() => ChannexOptions.Read(config));
    }

    [Fact]
    public void Reviews_and_messages_are_on_unless_switched_off()
    {
        static ChannexOptions Read(params (string Key, string Value)[] settings) => ChannexOptions.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>("Channex:" + s.Key, s.Value))).Build());

        ChannexOptions o = Read(("ApiKey", "k"));
        Assert.True(o is { Reviews: true, Messages: true });
        Assert.False(Read(("ApiKey", "k"), ("Messages", "false")).Messages);
        // Without Channex there is nothing to protect.
        Assert.False(Read().Enabled);
    }

    private static async Task Until(Func<Task<bool>> done)
    {
        for (int i = 0; i < 100; i++)
        {
            if (await done())
            {
                return;
            }
            await Task.Delay(200);
        }
        Assert.Fail("It did not happen within 20 seconds.");
    }
}
