// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text.Json;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

public sealed class RealEstateApiTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static HouseInput House(string name = "Seaside flat", RentalMode mode = RentalMode.ShortLet, decimal? price = 100_000m) => new(
        name, "1 Shore Road", "bn1 1aa", PropertyType.Flat, Tenure.Leasehold, 2, price, new DateOnly(2024, 5, 1), mode, 120m, null, null, Currency: "GBP");

    private static BookingInput Stay(DateOnly checkIn, DateOnly checkOut, BookingStatus status = BookingStatus.Confirmed, decimal gross = 500m, decimal fees = 100m) =>
        new("Ada", checkIn, checkOut, 2, BookingChannel.Airbnb, gross, fees, status, null);

    private static MaintenanceInput Task(string title, DateOnly due, MaintenanceStatus status = MaintenanceStatus.Planned,
        Recurrence recurrence = Recurrence.None, decimal? actual = null) =>
        new(title, MaintenanceCategory.Safety, MaintenancePriority.Normal, due, status, "Gas Co", 80m, actual, null, recurrence, null);

    private static async Task<HouseDto> NewHouse(HttpClient c, HouseInput? input = null) =>
        await (await c.Post("/api/v1/houses", input ?? House())).Read<HouseDto>();

    [Fact]
    public async Task Without_a_token_every_call_is_401()
    {
        HttpClient anonymous = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/houses")).StatusCode);
        HttpClient unknown = api.CreateClient();
        unknown.DefaultRequestHeaders.Authorization = new("Bearer", "not-a-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await unknown.GetAsync("/api/v1/summary")).StatusCode);
    }

    [Fact]
    public async Task A_user_with_no_fbmcp_role_is_403()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await api.As("norole", "").GetAsync("/api/v1/houses")).StatusCode);
    }

    [Fact]
    public async Task A_viewer_creates_reads_updates_and_deletes_their_house()
    {
        HttpClient c = api.As("crud-owner");
        HouseDto h = await NewHouse(c);
        Assert.Equal("BN1 1AA", h.Postcode);
        Assert.Equal("BN1", h.PostcodeDistrict);
        Assert.Null(h.City);
        Assert.Null(h.SquareFeet);

        List<HouseDto> all = await (await c.GetAsync("/api/v1/houses")).Read<List<HouseDto>>();
        Assert.Contains(all, x => x.Id == h.Id);

        HouseDto renamed = await (await c.Put($"/api/v1/houses/{h.Id}", House("Harbour flat") with { Archived = true })).Read<HouseDto>();
        Assert.Equal("Harbour flat", renamed.Name);
        Assert.True(renamed.Archived);
        Assert.DoesNotContain(await (await c.GetAsync("/api/v1/houses?archived=false")).Read<List<HouseDto>>(), x => x.Id == h.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/v1/houses/{h.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/v1/houses/{h.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_users_house_is_404_everywhere()
    {
        HttpClient owner = api.As("crud-alice");
        HttpClient other = api.As("crud-bob");
        HouseDto h = await NewHouse(owner);

        Assert.DoesNotContain(await (await other.GetAsync("/api/v1/houses")).Read<List<HouseDto>>(), x => x.Id == h.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Put($"/api/v1/houses/{h.Id}", House("Mine now"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/houses/{h.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}/bookings")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 4, 1), new(2026, 4, 3)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}/maintenance")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}/ledger")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}/summary")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}/facts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Post($"/api/v1/houses/{h.Id}/facts", new FactInput("Mine", null, null, null, FactAudience.Anyone))).StatusCode);

        // A child of the owner's house cannot be reached through the other user's house either.
        BookingDto b = await (await owner.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 4, 1), new(2026, 4, 3)))).Read<BookingDto>();
        HouseDto theirs = await NewHouse(other);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/houses/{theirs.Id}/bookings/{b.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/houses/{h.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_house_keeps_its_location_and_size()
    {
        HttpClient c = api.As("crud-details");
        HouseDto h = await NewHouse(c, House() with
        {
            Neighbourhood = " Kemptown ",
            City = "Brighton",
            Country = "United Kingdom",
            Bathrooms = 1,
            SquareFeet = 650,
            YearBuilt = 1890,
        });
        HouseDto read = await (await c.GetAsync($"/api/v1/houses/{h.Id}")).Read<HouseDto>();
        Assert.Equal("Kemptown", read.Neighbourhood);
        Assert.Equal("Brighton", read.City);
        Assert.Equal("United Kingdom", read.Country);
        Assert.Equal(1, read.Bathrooms);
        Assert.Equal(650, read.SquareFeet);
        Assert.Equal(1890, read.YearBuilt);

        HouseDto cleared = await (await c.Put($"/api/v1/houses/{h.Id}", House() with { City = "  " })).Read<HouseDto>();
        Assert.Null(cleared.City);
        Assert.Null(cleared.SquareFeet);
    }

    [Fact]
    public async Task A_house_needs_no_postcode_and_keeps_its_place_and_value()
    {
        HttpClient c = api.As("crud-place");
        HouseDto h = await NewHouse(c, House() with
        {
            Postcode = null,
            PlaceId = "dubai/marsa-dubai",
            Currency = "AED",
            SizeUnit = SizeUnit.SquareMetres,
            SquareFeet = 915,
            CurrentValue = 1_900_000m,
            Type = PropertyType.Villa,
        });
        HouseDto read = await (await c.GetAsync($"/api/v1/houses/{h.Id}")).Read<HouseDto>();
        Assert.Equal(("", "", "dubai/marsa-dubai", "AED"), (read.Postcode, read.PostcodeDistrict, read.PlaceId, read.Currency));
        Assert.Equal((SizeUnit.SquareMetres, 915, 1_900_000m, PropertyType.Villa), (read.SizeUnit, read.SquareFeet, read.CurrentValue, read.Type));
    }

    [Fact]
    public async Task Money_of_two_currencies_is_never_added_up()
    {
        HttpClient c = api.As("crud-currencies");
        HouseDto uk = await NewHouse(c), uk2 = await NewHouse(c, House("Second")), dubai = await NewHouse(c, House("Marina") with { Currency = "AED" });
        foreach ((HouseDto h, decimal amount) in new[] { (uk, 10m), (uk2, 20m), (dubai, 5000m) })
        {
            await (await c.Post($"/api/v1/houses/{h.Id}/ledger", new LedgerInput(new(2026, 3, 10), LedgerKind.Income, LedgerCategory.Rent, amount, null))).Read<LedgerDto>();
        }

        PortfolioSummary most = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal(["GBP", "AED"], most.Currencies);
        Assert.Equal(("GBP", 30m, 3), (most.Currency, most.IncomeMonth, most.HouseCount));
        PortfolioSummary aed = await (await c.GetAsync("/api/v1/summary?currency=AED")).Read<PortfolioSummary>();
        Assert.Equal(("AED", 5000m, 5000m, 3), (aed.Currency, aed.IncomeMonth, aed.Months[^1].Income, aed.Houses.Count));
    }

    [Fact]
    public async Task Invalid_input_is_400_with_the_fields()
    {
        HttpClient c = api.As("crud-validate");
        HttpResponseMessage r = await c.Post("/api/v1/houses", House("") with { Currency = "pounds", Postcode = new string('1', 17), Bedrooms = -1, SquareFeet = 0, YearBuilt = 99, City = new string('x', 101) });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        JsonElement errors = doc.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("postcode", out _));
        Assert.True(errors.TryGetProperty("currency", out _));
        Assert.True(errors.TryGetProperty("bedrooms", out _));
        Assert.True(errors.TryGetProperty("squareFeet", out _));
        Assert.True(errors.TryGetProperty("yearBuilt", out _));
        Assert.True(errors.TryGetProperty("city", out _));

        HouseDto h = await NewHouse(c);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 4, 3), new(2026, 4, 3)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 4, 1), new(2026, 4, 3), fees: 900m))).StatusCode);
    }

    [Fact]
    public async Task Overlapping_bookings_are_409_but_cancelled_and_back_to_back_ones_are_fine()
    {
        HttpClient c = api.As("crud-bookings");
        HouseDto h = await NewHouse(c);
        string url = $"/api/v1/houses/{h.Id}/bookings";
        BookingDto first = await (await c.Post(url, Stay(new(2026, 5, 1), new(2026, 5, 5)))).Read<BookingDto>();
        Assert.Equal(4, first.Nights);
        Assert.Equal(400m, first.NetAmount);

        Assert.Equal(HttpStatusCode.Conflict, (await c.Post(url, Stay(new(2026, 5, 4), new(2026, 5, 6)))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await c.Post(url, Stay(new(2026, 5, 5), new(2026, 5, 7)))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await c.Post(url, Stay(new(2026, 5, 2), new(2026, 5, 3), BookingStatus.Cancelled))).StatusCode);

        // Moving a booking onto itself is not a clash.
        Assert.Equal(HttpStatusCode.OK, (await c.Put($"{url}/{first.Id}", Stay(new(2026, 5, 1), new(2026, 5, 4)))).StatusCode);

        IReadOnlyList<BookingDto> may = await (await c.GetAsync($"{url}?from=2026-05-01&to=2026-06-01")).Items<BookingDto>();
        Assert.Equal(3, may.Count);
    }

    [Fact]
    public async Task Finishing_a_task_records_its_cost_and_schedules_the_next_one()
    {
        HttpClient c = api.As("crud-maintenance");
        HouseDto h = await NewHouse(c);
        string url = $"/api/v1/houses/{h.Id}/maintenance";
        MaintenanceSaved created = await (await c.Post(url, Task("Gas safety check", new(2026, 3, 1), recurrence: Recurrence.Yearly))).Read<MaintenanceSaved>();
        Assert.True(created.Task.Overdue);
        Assert.Null(created.Next);

        MaintenanceSaved done = await (await c.Put($"{url}/{created.Task.Id}",
            Task("Gas safety check", new(2026, 3, 1), MaintenanceStatus.Done, Recurrence.Yearly, actual: 95m))).Read<MaintenanceSaved>();
        Assert.Equal(new DateOnly(2026, 3, 15), done.Task.CompletedOn);
        Assert.False(done.Task.Overdue);
        Assert.NotNull(done.Next);
        Assert.Equal(new DateOnly(2027, 3, 1), done.Next!.DueDate);
        Assert.Equal(MaintenanceStatus.Planned, done.Next.Status);

        IReadOnlyList<LedgerDto> ledger = await (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Items<LedgerDto>();
        LedgerDto cost = Assert.Single(ledger);
        Assert.Equal(95m, cost.Amount);
        Assert.Equal(LedgerKind.Expense, cost.Kind);
        Assert.Equal(created.Task.Id, cost.MaintenanceTaskId);

        // Saving it again as done does not make another next task; a new cost moves the expense.
        MaintenanceSaved again = await (await c.Put($"{url}/{created.Task.Id}",
            Task("Gas safety check", new(2026, 3, 1), MaintenanceStatus.Done, Recurrence.Yearly, actual: 110m))).Read<MaintenanceSaved>();
        Assert.Null(again.Next);
        Assert.Equal(110m, Assert.Single(await (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Items<LedgerDto>()).Amount);
        Assert.Equal(2, (await (await c.GetAsync(url)).Items<MaintenanceDto>()).Count);
        Assert.Single(await (await c.GetAsync($"{url}?open=true")).Items<MaintenanceDto>());

        // Deleting the task deletes its expense.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"{url}/{created.Task.Id}")).StatusCode);
        Assert.Empty(await (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Items<LedgerDto>());
    }

    [Fact]
    public async Task The_summary_adds_up_bookings_ledger_occupancy_and_the_timeline()
    {
        HttpClient c = api.As("crud-summary");
        HouseDto h = await NewHouse(c);
        HouseDto own = await NewHouse(c, House("Own home", RentalMode.OwnUse, null));
        // 4 nights at 100 net each: 27 and 28 February, 1 and 2 March.
        await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 2, 27), new(2026, 3, 3)))).Read<BookingDto>();
        // Tentative: on the timeline, not in the money.
        await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 3, 20), new(2026, 3, 22), BookingStatus.Tentative))).Read<BookingDto>();
        await (await c.Post($"/api/v1/houses/{h.Id}/ledger", new LedgerInput(new(2026, 3, 10), LedgerKind.Expense, LedgerCategory.Utilities, 50m, "Power"))).Read<LedgerDto>();
        await (await c.Post($"/api/v1/houses/{own.Id}/ledger", new LedgerInput(new(2026, 1, 10), LedgerKind.Income, LedgerCategory.Other, 30m, null))).Read<LedgerDto>();
        await (await c.Post($"/api/v1/houses/{h.Id}/maintenance", Task("Smoke alarms", new(2026, 3, 10)))).Read<MaintenanceSaved>();
        await (await c.Post($"/api/v1/houses/{h.Id}/maintenance", Task("Boiler service", new(2026, 3, 25)))).Read<MaintenanceSaved>();

        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal(new DateOnly(2026, 3, 15), s.AsOf);
        Assert.Equal(2, s.HouseCount);
        Assert.Equal(200m, s.IncomeMonth);
        Assert.Equal(200m, s.IncomeLastMonth);
        Assert.Equal(430m, s.IncomeYtd);
        Assert.Equal(50m, s.CostsMonth);
        Assert.Equal(380m, s.NetYtd);
        Assert.Equal(Math.Round(2d / 31, 4), s.OccupancyMonth);
        Assert.Equal(1, s.OverdueTasks);
        Assert.Equal(1, s.DueSoonTasks);
        Assert.Equal(12, s.Months.Count);
        Assert.Equal("2026-03", s.Months[^1].Month);
        Assert.Equal(150m, s.Months[^1].Net);
        Assert.Equal(0d, s.Months[0].Occupancy);

        Assert.Equal(
            [UpcomingKind.Maintenance, UpcomingKind.CheckIn, UpcomingKind.CheckOut, UpcomingKind.Maintenance],
            s.Upcoming.Select(u => u.Kind));
        Assert.True(s.Upcoming[0].Overdue);

        HouseFigures card = Assert.Single(s.Houses, x => x.Id == h.Id);
        Assert.Equal(350m, card.Net12m);
        Assert.Null(card.Roi); // The records start last month.
        Assert.Null(s.Roi);
        Assert.Equal(2, card.OpenTasks);
        Assert.Equal(1, card.OverdueTasks);
        Assert.Null(Assert.Single(s.Houses, x => x.Id == own.Id).OccupancyMonth);

        PortfolioSummary one = await (await c.GetAsync($"/api/v1/houses/{own.Id}/summary")).Read<PortfolioSummary>();
        Assert.Equal(1, one.HouseCount);
        Assert.Equal(30m, one.IncomeYtd);
        Assert.Null(one.OccupancyMonth);
        Assert.Empty(one.Upcoming);
    }

    private static async Task Enter(HttpClient c, HouseDto h, DateOnly day, LedgerKind kind, LedgerCategory category, decimal amount) =>
        await (await c.Post($"/api/v1/houses/{h.Id}/ledger", new LedgerInput(day, kind, category, amount, null))).Read<LedgerDto>();

    private static Task Rent(HttpClient c, HouseDto h, DateOnly day, decimal amount) =>
        Enter(c, h, day, LedgerKind.Income, LedgerCategory.Rent, amount);

    [Fact]
    public async Task The_return_is_of_12_full_months_without_the_mortgage()
    {
        // Today is 15 March 2026: the 12 full months are March 2025 to February 2026.
        HttpClient c = api.As("crud-roi");
        HouseDto h = await NewHouse(c, House("Let", RentalMode.LongLet));
        await Rent(c, h, new(2025, 2, 28), 5_000m); // Before the 12 months.
        await Rent(c, h, new(2025, 3, 1), 4_000m);
        await Rent(c, h, new(2026, 2, 28), 6_000m);
        await Rent(c, h, new(2026, 3, 1), 7_000m); // This month is not over.
        await Enter(c, h, new(2025, 6, 1), LedgerKind.Expense, LedgerCategory.Insurance, 1_500m);
        await Enter(c, h, new(2025, 6, 1), LedgerKind.Expense, LedgerCategory.Mortgage, 9_000m);

        HouseDto loss = await NewHouse(c, House("Loss", RentalMode.LongLet, 300_000m));
        await Rent(c, loss, new(2025, 3, 31), 1_000m);
        await Enter(c, loss, new(2025, 9, 1), LedgerKind.Expense, LedgerCategory.Maintenance, 4_000m);

        HouseDto euro = await NewHouse(c, House("Euro", RentalMode.LongLet) with { Currency = "EUR" });
        await Rent(c, euro, new(2025, 3, 5), 2_000m);

        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary?currency=GBP")).Read<PortfolioSummary>();
        RoiFigures? Of(HouseDto x) => Assert.Single(s.Houses, y => y.Id == x.Id).Roi;
        Assert.Equal(new RoiFigures(10_000m, 1_500m, 8_500m, 100_000m, 0.085, 9_000m, 1), Of(h));
        Assert.Equal(new RoiFigures(1_000m, 4_000m, -3_000m, 300_000m, -0.01, 0m, 1), Of(loss));
        Assert.Equal(new RoiFigures(2_000m, 0m, 2_000m, 100_000m, 0.02, 0m, 1), Of(euro));
        // Of the pounds only: the prices are added up too, not the shares.
        Assert.Equal(new RoiFigures(11_000m, 5_500m, 5_500m, 400_000m, 0.0138, 9_000m, 2), s.Roi);

        PortfolioSummary one = await (await c.GetAsync($"/api/v1/houses/{h.Id}/summary")).Read<PortfolioSummary>();
        Assert.Equal(Of(h), one.Roi);
    }

    [Fact]
    public async Task A_stay_across_the_first_day_counts_only_its_nights_inside()
    {
        HttpClient c = api.As("crud-roi-stay");
        HouseDto h = await NewHouse(c);
        // 4 nights at 100 net each: two in February 2025, two in March.
        await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2025, 2, 27), new(2025, 3, 3)))).Read<BookingDto>();
        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal(200m, s.Roi!.Income);
        Assert.Equal(0m, Assert.Single(s.Houses).Net12m); // The other figures keep their months.
    }

    [Fact]
    public async Task Without_the_details_there_is_no_return()
    {
        HttpClient c = api.As("crud-roi-none");
        await NewHouse(c, House("Empty"));
        HouseDto noPrice = await NewHouse(c, House("No price", RentalMode.LongLet, null));
        await Rent(c, noPrice, new(2025, 3, 1), 900m);
        HouseDto recent = await NewHouse(c, House("Recent", RentalMode.LongLet));
        await Rent(c, recent, new(2025, 4, 1), 900m);
        HouseDto own = await NewHouse(c, House("Own", RentalMode.OwnUse));
        await Rent(c, own, new(2025, 3, 1), 900m);
        HouseDto costsOnly = await NewHouse(c, House("Costs only", RentalMode.LongLet));
        await Enter(c, costsOnly, new(2025, 3, 1), LedgerKind.Expense, LedgerCategory.Tax, 900m);

        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal(5, s.HouseCount);
        Assert.All(s.Houses, x => Assert.Null(x.Roi));
        Assert.Null(s.Roi);
    }

    [Theory]
    [InlineData("2026-03-01", Recurrence.Monthly, "2026-03-15", "2026-04-01")]
    [InlineData("2026-01-31", Recurrence.Monthly, "2026-01-31", "2026-02-28")]
    [InlineData("2025-06-01", Recurrence.Quarterly, "2026-03-15", "2026-06-01")]
    [InlineData("2024-03-01", Recurrence.Yearly, "2026-03-15", "2027-03-01")]
    public void The_next_due_day_is_the_first_step_after_the_task_was_done(string due, Recurrence r, string done, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            FinishedTasks.NextDue(DateOnly.Parse(due, System.Globalization.CultureInfo.InvariantCulture), r,
                DateOnly.Parse(done, System.Globalization.CultureInfo.InvariantCulture)));

    private static TenancyInput Let(DateOnly from, DateOnly? to, int rentDay = 1) => new("Grace", from, to, 900m, 1_800m, rentDay, null);

    [Fact]
    public async Task Bookings_and_tenancies_share_one_calendar()
    {
        HttpClient c = api.As("crud-calendar");
        HouseDto h = await NewHouse(c);
        string stays = $"/api/v1/houses/{h.Id}/bookings", lets = $"/api/v1/houses/{h.Id}/tenancies";
        await (await c.Post(stays, Stay(new(2026, 5, 1), new(2026, 5, 5)))).Read<BookingDto>();

        Assert.Equal(HttpStatusCode.Conflict, (await c.Post(lets, Let(new(2026, 5, 4), new(2026, 9, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.Post(lets, Let(new(2026, 4, 1), null))).StatusCode); // No end runs into it.
        TenancyDto t = await (await c.Post(lets, Let(new(2026, 5, 5), new(2026, 9, 1)))).Read<TenancyDto>();

        HttpResponseMessage clash = await c.Post(stays, Stay(new(2026, 8, 31), new(2026, 9, 2)));
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Contains("tenancy of Grace", await clash.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, (await c.Post(stays, Stay(new(2026, 6, 1), new(2026, 6, 2), BookingStatus.Cancelled))).StatusCode);
        // The day they move out is free.
        Assert.Equal(HttpStatusCode.Created, (await c.Post(stays, Stay(new(2026, 9, 1), new(2026, 9, 2)))).StatusCode);

        // A tenancy does not clash with itself, but it cannot grow over a booking.
        Assert.Equal(HttpStatusCode.OK, (await c.Put($"{lets}/{t.Id}", Let(new(2026, 5, 6), new(2026, 8, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.Put($"{lets}/{t.Id}", Let(new(2026, 5, 6), null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post(lets, Let(new(2027, 1, 1), new(2027, 1, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post(lets, Let(new(2027, 1, 1), null, rentDay: 32))).StatusCode);
    }

    [Fact]
    public async Task Two_saves_at_once_cannot_take_the_same_nights()
    {
        HttpClient c = api.As("crud-race");
        HouseDto h = await NewHouse(c);
        HttpResponseMessage[] all = await System.Threading.Tasks.Task.WhenAll(Enumerable.Range(0, 12).Select(i => i % 2 == 0
            ? c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 7, 1), new(2026, 7, 5)))
            : c.Post($"/api/v1/houses/{h.Id}/tenancies", Let(new(2026, 7, 2), null))));
        Assert.Single(all, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(11, all.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_paid_rent_is_income_once_and_deleting_it_makes_it_unpaid()
    {
        // Today is 15 March 2026, and the tenancy is entered today: March is the first rent asked for here.
        HttpClient c = api.As("crud-rent");
        HouseDto h = await NewHouse(c, House("Let", RentalMode.LongLet));
        string lets = $"/api/v1/houses/{h.Id}/tenancies";
        TenancyDto t = await (await c.Post(lets, Let(new(2025, 6, 1), null))).Read<TenancyDto>();
        Assert.Equal(
            [new RentDto(new(2026, 3, 1), 900m, null, true), new RentDto(new(2026, 4, 1), 900m, null, false)], t.Rents);

        PortfolioSummary owed = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal([(UpcomingKind.Rent, true), (UpcomingKind.Rent, false)], owed.Upcoming.Select(u => (u.Kind, u.Overdue)));
        Assert.Equal((0m, 0), (owed.IncomeMonth, owed.OverdueTasks)); // Money counts when it is in; tasks are maintenance.

        string pay = $"{lets}/{t.Id}/rents";
        TenancyDto paid = await (await c.Post(pay, new RentPaidInput(new(2026, 3, 1), new(2026, 3, 3), 850m))).Read<TenancyDto>();
        Assert.Equal(new RentDto(new(2026, 3, 1), 850m, new(2026, 3, 3), false), paid.Rents[0]);
        Assert.Equal(HttpStatusCode.Conflict, (await c.Post(pay, new RentPaidInput(new(2026, 3, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post(pay, new RentPaidInput(new(2026, 3, 2)))).StatusCode);
        Assert.Equal(850m, (await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>()).IncomeMonth);

        string ledger = $"/api/v1/houses/{h.Id}/ledger";
        LedgerDto entry = Assert.Single(await (await c.GetAsync(ledger)).Items<LedgerDto>());
        Assert.Equal((LedgerKind.Income, LedgerCategory.Rent, t.Id), (entry.Kind, entry.Category, entry.TenancyId));
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"{ledger}/{entry.Id}")).StatusCode);
        Assert.Null(Assert.Single(await (await c.GetAsync(lets)).Read<List<TenancyDto>>()).Rents[0].PaidOn);

        // Paid again, the money stays when the tenancy goes, and with the house everything goes.
        await (await c.Post(pay, new RentPaidInput(new(2026, 3, 1)))).Read<TenancyDto>();
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"{lets}/{t.Id}")).StatusCode);
        Assert.Null(Assert.Single(await (await c.GetAsync(ledger)).Items<LedgerDto>()).TenancyId);
        TenancyDto next = await (await c.Post(lets, Let(new(2026, 3, 1), null))).Read<TenancyDto>();
        await (await c.Post($"{lets}/{next.Id}/rents", new RentPaidInput(new(2026, 3, 1)))).Read<TenancyDto>();
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/v1/houses/{h.Id}")).StatusCode);
    }

    [Fact]
    public async Task All_houses_have_one_list_of_tasks_tenancies_and_money()
    {
        // Today is 15 March 2026.
        HttpClient c = api.As("crud-all");
        HouseDto flat = await NewHouse(c), loft = await NewHouse(c, House("Loft", RentalMode.LongLet));
        HouseDto villa = await NewHouse(c, House("Villa") with { Currency = "AED" });
        HouseDto gone = await NewHouse(c, House("Gone") with { Archived = true });
        static string Of(HouseDto h, string what) => $"/api/v1/houses/{h.Id}/{what}";

        await c.Post(Of(flat, "maintenance"), Task("Late", new(2026, 3, 1)));
        await c.Post(Of(loft, "maintenance"), Task("Soon", new(2026, 3, 20)));
        await c.Post(Of(loft, "maintenance"), Task("Boiler", new(2026, 3, 2), MaintenanceStatus.Done, actual: 70m)); // Done today.
        await c.Post(Of(gone, "maintenance"), Task("Hidden", new(2026, 3, 2)));
        Assert.Equal(["Late", "Soon"],
            (await (await c.GetAsync("/api/v1/maintenance")).Read<List<MaintenanceDto>>()).Select(t => t.Title));
        Assert.Equal(["Late", "Boiler", "Soon"],
            (await (await c.GetAsync("/api/v1/maintenance?doneSince=2026-03-15")).Read<List<MaintenanceDto>>()).Select(t => t.Title));
        Assert.Equal(2, (await (await c.GetAsync("/api/v1/maintenance?doneSince=2026-03-16")).Read<List<MaintenanceDto>>()).Count);

        TenancyDto let = await (await c.Post(Of(loft, "tenancies"), Let(new(2026, 3, 1), null))).Read<TenancyDto>();
        await c.Post(Of(loft, $"tenancies/{let.Id}/rents"), new RentPaidInput(new(2026, 3, 1)));
        TenancyDto listed = Assert.Single(await (await c.GetAsync("/api/v1/tenancies")).Read<List<TenancyDto>>());
        Assert.Equal((let.Id, true), (listed.Id, listed.Rents[0].PaidOn is not null));

        // Four nights at 100 net: two in February, two in March. A tentative one earns nothing.
        await c.Post(Of(flat, "bookings"), Stay(new(2026, 2, 27), new(2026, 3, 3)));
        await c.Post(Of(flat, "bookings"), Stay(new(2026, 3, 5), new(2026, 3, 6), BookingStatus.Tentative));
        await c.Post(Of(villa, "ledger"), new LedgerInput(new(2026, 3, 4), LedgerKind.Expense, LedgerCategory.Tax, 5_000m, null));
        await c.Post(Of(gone, "ledger"), new LedgerInput(new(2026, 3, 4), LedgerKind.Expense, LedgerCategory.Tax, 1m, null));

        List<CurrencyMoney> money = await (await c.GetAsync("/api/v1/money?from=2026-01-01&to=2026-04-01")).Read<List<CurrencyMoney>>();
        Assert.Equal(["GBP", "AED"], money.Select(m => m.Currency));
        CurrencyMoney gbp = money[0];
        Assert.Equal((1_300m, 70m, 1_230m), (gbp.Income, gbp.Costs, gbp.Net));
        Assert.Equal([("2026-01", 0m), ("2026-02", 200m), ("2026-03", 1_100m)], gbp.Months.Select(m => (m.Month, m.Income)));
        Assert.Equal([new MoneyPart(LedgerCategory.Rent, 900m), new MoneyPart(null, 400m)], gbp.IncomeParts);
        Assert.Equal([new MoneyPart(LedgerCategory.Maintenance, 70m)], gbp.CostParts);
        Assert.Equal([("Loft", 830m), ("Seaside flat", 400m)], gbp.Houses.Select(h => (h.Name, h.Net)));
        Assert.Equal(-5_000m, money[1].Net);

        // The same period of the summary says the same.
        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary?currency=GBP")).Read<PortfolioSummary>();
        Assert.Equal((s.IncomeYtd, s.CostsYtd, s.NetYtd), (gbp.Income, gbp.Costs, gbp.Net));

        Assert.Equal(3, (await (await c.GetAsync("/api/v1/ledger?from=2026-03-01&to=2026-04-01")).Read<List<LedgerDto>>()).Count);
        Assert.Empty(await (await c.GetAsync("/api/v1/ledger?from=2026-02-01&to=2026-03-01")).Read<List<LedgerDto>>());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/v1/money?from=2024-01-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/v1/ledger?from=2026-03-01&to=2026-03-01")).StatusCode);

        HttpClient other = api.As("crud-all-other");
        Assert.Empty(await (await other.GetAsync("/api/v1/money?from=2026-01-01&to=2026-04-01")).Read<List<CurrencyMoney>>());
        Assert.Empty(await (await other.GetAsync("/api/v1/maintenance")).Read<List<MaintenanceDto>>());
        Assert.Empty(await (await other.GetAsync("/api/v1/tenancies")).Read<List<TenancyDto>>());
        Assert.Empty(await (await other.GetAsync("/api/v1/ledger?from=2026-03-01&to=2026-04-01")).Read<List<LedgerDto>>());
    }

    [Fact]
    public async Task No_list_of_a_house_leaves_something_out_without_saying_so()
    {
        // Today is 15 March 2026. Each list is longer than one page can be.
        HttpClient c = api.As("crud-long");
        HouseDto h = await NewHouse(c);
        await api.Db(async db =>
        {
            // The newest booking ends on 1 March 2026; one more arrives this week.
            await db.Database.ExecuteSqlAsync(
                $"""
                 WITH someone AS (INSERT INTO people (id, owner_id, created_at) VALUES (gen_random_uuid(), 'user-crud-long', now()) RETURNING id)
                 INSERT INTO bookings (id, house_id, person_id, code, check_in, check_out, guests, channel, gross_amount, fees, status, created_at, updated_at)
                 SELECT gen_random_uuid(), {h.Id}, someone.id, 'L' || i, date '2026-03-01' - i, date '2026-03-01' - i + 1, 1, 'Direct', 100, 0, 'Confirmed', now(), now()
                 FROM generate_series(1, 2100) i, someone
                 """);
            // All on the same day, so that only the id says which comes first.
            await db.Database.ExecuteSqlAsync(
                $"""
                 INSERT INTO ledger_entries (id, house_id, date, kind, category, amount, created_at, updated_at)
                 SELECT gen_random_uuid(), {h.Id}, date '2025-06-01', 'Expense', 'Utilities', i, timestamptz '2025-06-01', now() FROM generate_series(1, 1200) i
                 """);
            MaintenanceTask Task(string title, DateOnly due, DateOnly? done) => new()
            {
                Id = Guid.NewGuid(),
                HouseId = h.Id,
                Title = title,
                Category = MaintenanceCategory.Safety,
                Priority = MaintenancePriority.Normal,
                DueDate = due,
                Status = done is null ? MaintenanceStatus.Planned : MaintenanceStatus.Done,
                CompletedOn = done,
            };
            db.Maintenance.AddRange(Enumerable.Range(1, 2100).Select(i => Task($"Old {i}", new DateOnly(2025, 1, 1).AddDays(-i), new(2025, 1, 1))));
            db.Maintenance.AddRange(Enumerable.Range(1, 60).Select(i => Task($"Late {i}", new DateOnly(2026, 3, 1).AddDays(-i), null)));
            await db.SaveChangesAsync();
        });
        BookingDto next = await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 3, 17), new(2026, 3, 19)))).Read<BookingDto>();

        async Task<List<T>> All<T>(string list, int expected)
        {
            List<T> rows = [];
            for (int page = 1; page == 1 || rows.Count < expected; page++)
            {
                PageOf<T> p = await (await c.GetAsync($"/api/v1/houses/{h.Id}/{list}?page={page}&pageSize=500")).Read<PageOf<T>>();
                Assert.Equal(expected, p.Total);
                Assert.NotEmpty(p.Items);
                rows.AddRange(p.Items);
            }
            return rows;
        }

        List<BookingDto> stays = await All<BookingDto>("bookings", 2101);
        Assert.Equal(next.Id, stays[0].Id);
        Assert.Equal(2101, stays.Select(b => b.Id).Distinct().Count());
        Assert.Equal(1200, (await All<LedgerDto>("ledger", 1200)).Select(e => e.Id).Distinct().Count());
        List<MaintenanceDto> tasks = await All<MaintenanceDto>("maintenance", 2160);
        Assert.Equal(["Late 60", "Late 59"], tasks.Take(2).Select(t => t.Title));
        Assert.Equal(["Late 1", "Old 1", "Old 2"], tasks.Skip(59).Take(3).Select(t => t.Title));

        PageOf<BookingDto> first = await (await c.GetAsync($"/api/v1/houses/{h.Id}/bookings")).Read<PageOf<BookingDto>>();
        Assert.Equal((100, 2101), (first.Items.Count, first.Total));
        PageOf<BookingDto> beyond = await (await c.GetAsync($"/api/v1/houses/{h.Id}/bookings?page=99")).Read<PageOf<BookingDto>>();
        Assert.Equal((0, 2101), (beyond.Items.Count, beyond.Total));
        foreach (string wrong in new[] { "page=0", "pageSize=0", "pageSize=501" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger?{wrong}")).StatusCode);
        }

        // The arrival is not hidden behind the sixty late tasks.
        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal(60, s.Upcoming.Count(u => u.Overdue));
        Assert.Contains(s.Upcoming, u => u.Kind == UpcomingKind.CheckIn && u.ItemId == next.Id);
    }

    [Fact]
    public async Task Everyone_who_stays_is_listed_for_the_search_and_only_to_the_owner()
    {
        HttpClient c = api.As("crud-people");
        HouseDto h = await NewHouse(c);
        BookingDto old = await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2024, 5, 1), new(2024, 5, 4)))).Read<BookingDto>();
        BookingDto off = await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 5, 1), new(2026, 5, 4), BookingStatus.Cancelled))).Read<BookingDto>();
        TenancyDto let = await (await c.Post($"/api/v1/houses/{h.Id}/tenancies", Let(new(2026, 3, 1), null))).Read<TenancyDto>();

        List<PersonDto> people = await (await c.GetAsync("/api/v1/people")).Read<List<PersonDto>>();
        Assert.Equal([off.Id, let.Id, old.Id], people.Select(p => p.Id));
        Assert.Equal([true, false, false], people.Select(p => p.Cancelled));
        Assert.Equal((StayKind.Tenancy, h.Id, let.TenantName, null), (people[1].Kind, people[1].HouseId, people[1].Name, people[1].To));
        Assert.Empty(await (await api.As("crud-people-other").GetAsync("/api/v1/people")).Read<List<PersonDto>>());
    }

    [Fact]
    public void Rent_day_31_is_the_last_day_of_a_shorter_month_and_rent_stops_at_the_end()
    {
        var t = new Tenancy
        {
            StartsOn = new(2026, 1, 31),
            EndsOn = new(2026, 4, 30),
            MonthlyRent = 500m,
            RentDay = 31,
            CreatedAt = new(2026, 1, 5, 0, 0, 0, TimeSpan.Zero),
        };
        Assert.Equal([new(2026, 1, 31), new(2026, 2, 28), new(2026, 3, 31)],
            Rents.Of(t, [], new(2026, 6, 1)).Select(r => r.DueOn));
    }

    [Fact]
    public async Task A_tenants_nights_count_in_the_occupancy_of_a_short_let()
    {
        HttpClient c = api.As("crud-winter");
        HouseDto h = await NewHouse(c);
        await (await c.Post($"/api/v1/houses/{h.Id}/tenancies", Let(new(2026, 3, 1), new(2026, 3, 11)))).Read<TenancyDto>();
        await (await c.Post($"/api/v1/houses/{h.Id}/bookings", Stay(new(2026, 3, 11), new(2026, 3, 13)))).Read<BookingDto>();
        PortfolioSummary s = await (await c.GetAsync("/api/v1/summary")).Read<PortfolioSummary>();
        Assert.Equal(Math.Round(12d / 31, 4), s.OccupancyMonth);
    }

    [Fact]
    public async Task A_night_has_its_own_price_or_the_usual_one()
    {
        HttpClient c = api.As("crud-prices");
        HouseDto h = await NewHouse(c, House() with { MinNights = 2 });
        string url = $"/api/v1/houses/{h.Id}/prices";
        // Monday 6 April to Sunday 12 April 2026: its weekend nights are Friday 10 and Saturday 11.
        await (await c.Put(url, new PricesInput(new(2026, 4, 6), new(2026, 4, 12), NightsOfWeek.Weekend, 180m, 3))).Read<List<NightDto>>();
        List<NightDto> week = await (await c.GetAsync($"{url}?from=2026-04-06&to=2026-04-12")).Read<List<NightDto>>();
        Assert.Equal([120m, 120m, 120m, 120m, 180m, 180m, 120m], week.Select(n => n.Price!.Value));
        Assert.Equal([2, 2, 2, 2, 3, 3, 2], week.Select(n => n.MinNights));

        List<NightDto> friday = await (await c.Put(url, new PricesInput(new(2026, 4, 10), new(2026, 4, 10), NightsOfWeek.All, null, 5))).Read<List<NightDto>>();
        Assert.Equal(new NightDto(new(2026, 4, 10), 180m, 5, true), Assert.Single(friday)); // Its price stays.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Put(url, new PricesInput(new(2026, 4, 6), new(2026, 4, 12), NightsOfWeek.All, null, null))).StatusCode);
        List<NightDto> back = await (await c.Put(url, new PricesInput(new(2026, 4, 6), new(2026, 4, 12), NightsOfWeek.All, null, null, Reset: true))).Read<List<NightDto>>();
        Assert.All(back, n => Assert.Equal((120m, 2, false), (n.Price!.Value, n.MinNights, n.Own)));

        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"{url}?from=2026-04-06&to=2026-04-05")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"{url}?from=2026-01-01&to=2029-01-01")).StatusCode);
        HttpClient other = api.As("crud-prices-other");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{url}?from=2026-04-06&to=2026-04-12")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Put(url, new PricesInput(new(2026, 4, 6), new(2026, 4, 6), NightsOfWeek.All, 1m, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/houses/{h.Id}/tenancies")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Post($"/api/v1/houses/{h.Id}/tenancies", Let(new(2027, 1, 1), null))).StatusCode);
    }

    [Fact]
    public async Task A_house_keeps_what_the_booking_sites_ask_for()
    {
        HttpClient c = api.As("crud-listing");
        HouseInput full = House() with
        {
            MinNights = 2,
            MaxGuests = 4,
            TimeZone = "Asia/Dubai",
            ContactEmail = "me@example.com",
            ContactPhone = "+971 1",
            Latitude = 25.0805,
            Longitude = 55.1403,
        };
        HouseDto h = await NewHouse(c, full);
        Assert.Equal((2, 4, "Asia/Dubai", "me@example.com", "+971 1", 25.0805, 55.1403),
            (h.MinNights, h.MaxGuests, h.TimeZone, h.ContactEmail, h.ContactPhone, h.Latitude, h.Longitude));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post("/api/v1/houses", full with { TimeZone = "Dubai time" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post("/api/v1/houses", full with { Longitude = null })).StatusCode);
    }

    [Fact]
    public async Task A_house_keeps_what_guests_should_know()
    {
        HttpClient c = api.As("crud-facts");
        HouseDto h = await NewHouse(c);
        string url = $"/api/v1/houses/{h.Id}/facts";
        FactDto parking = await (await c.Post(url, new FactInput(" One space in the garage. ", "Is there parking?", "Vans do not fit.", " ", FactAudience.Anyone))).Read<FactDto>();
        Assert.Equal(("One space in the garage.", null), (parking.Text, parking.Topic));

        // Without a word on who may be told, it is kept to those who have a booking.
        using var silent = new StringContent("""{"text":"The Wi-Fi password is sea"}""", System.Text.Encoding.UTF8, "application/json");
        FactDto wifi = await (await c.PostAsync(url, silent)).Read<FactDto>();
        Assert.Equal(FactAudience.Booked, wifi.Audience);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post(url, new FactInput("  ", "Pets?", null, null, FactAudience.Anyone))).StatusCode);

        HouseFacts all = await (await c.GetAsync(url)).Read<HouseFacts>();
        Assert.Equal([parking.Id, wifi.Id], all.Items.Select(f => f.Id));
        Assert.Equal((24 + 17 + 16 + 25, 5000), (all.Used, all.Limit));

        FactDto changed = await (await c.Put($"{url}/{wifi.Id}", new FactInput("Ask us", null, null, "Wi-Fi", FactAudience.Booked))).Read<FactDto>();
        Assert.Equal("Wi-Fi", changed.Topic);
        HouseDto second = await NewHouse(c);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/v1/houses/{second.Id}/facts/{wifi.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"{url}/{wifi.Id}")).StatusCode);
        Assert.Single((await (await c.GetAsync(url)).Read<HouseFacts>()).Items);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/v1/houses/{h.Id}")).StatusCode);
    }

    [Fact]
    public async Task What_guests_should_know_has_one_limit_for_the_whole_house()
    {
        HttpClient c = api.As("crud-facts-limit");
        HouseDto h = await NewHouse(c);
        string url = $"/api/v1/houses/{h.Id}/facts";
        FactInput Long(int n) => new(new string('a', n), null, null, null, FactAudience.Anyone);

        // Two at once cannot both take the room that is left for one.
        HttpResponseMessage[] both = await System.Threading.Tasks.Task.WhenAll(c.Post(url, Long(3000)), c.Post(url, Long(3000)));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        FactDto first = Assert.Single((await (await c.GetAsync(url)).Read<HouseFacts>()).Items);

        // An entry's own old text does not count when it is changed.
        Assert.Equal(HttpStatusCode.OK, (await c.Put($"{url}/{first.Id}", Long(5000))).StatusCode);
        HttpResponseMessage over = await c.Put($"{url}/{first.Id}", Long(4999) with { Topic = "ab" });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
        Assert.Contains("1 character too long", await over.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(5000, (await (await c.GetAsync(url)).Read<HouseFacts>()).Used);
    }

    [Fact]
    public async Task The_OpenAPI_document_has_named_operations_and_string_enums()
    {
        HttpResponseMessage r = await api.As("crud-openapi").GetAsync("/openapi/crud.json");
        string json = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"listHouses\"", json, StringComparison.Ordinal);
        Assert.Contains("\"getPortfolioSummary\"", json, StringComparison.Ordinal);
        Assert.Contains("\"short-let\"", json, StringComparison.Ordinal);

        using JsonDocument doc = JsonDocument.Parse(json);
        string shape = JsonSerializer.Serialize(doc, Indented) + "\n";
        string file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/api/real-estate.openapi.json"));

        // FBMCP_CRUD_UPDATE_OPENAPI=1 refreshes the committed copy daph generates its client from.
        if (Environment.GetEnvironmentVariable("FBMCP_CRUD_UPDATE_OPENAPI") == "1")
        {
            await File.WriteAllTextAsync(file, shape);
        }
        Assert.Equal(await File.ReadAllTextAsync(file), shape);
    }
}
