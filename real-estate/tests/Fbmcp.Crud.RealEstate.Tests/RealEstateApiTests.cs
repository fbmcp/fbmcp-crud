// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text.Json;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Tests;

public sealed class RealEstateApiTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static HouseInput House(string name = "Seaside flat", RentalMode mode = RentalMode.ShortLet, decimal? price = 100_000m) => new(
        name, "1 Shore Road", "bn1 1aa", PropertyType.Flat, Tenure.Leasehold, 2, price, new DateOnly(2024, 5, 1), mode, 120m, null, null);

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
            Neighbourhood = " Kemptown ", City = "Brighton", Country = "United Kingdom", Bathrooms = 1, SquareFeet = 650, YearBuilt = 1890,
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
    public async Task Invalid_input_is_400_with_the_fields()
    {
        HttpClient c = api.As("crud-validate");
        HttpResponseMessage r = await c.Post("/api/v1/houses", House("") with { Postcode = "", Bedrooms = -1, SquareFeet = 0, YearBuilt = 99, City = new string('x', 101) });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        JsonElement errors = doc.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("postcode", out _));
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

        List<BookingDto> may = await (await c.GetAsync($"{url}?from=2026-05-01&to=2026-06-01")).Read<List<BookingDto>>();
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

        List<LedgerDto> ledger = await (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Read<List<LedgerDto>>();
        LedgerDto cost = Assert.Single(ledger);
        Assert.Equal(95m, cost.Amount);
        Assert.Equal(LedgerKind.Expense, cost.Kind);
        Assert.Equal(created.Task.Id, cost.MaintenanceTaskId);

        // Saving it again as done does not make another next task; a new cost moves the expense.
        MaintenanceSaved again = await (await c.Put($"{url}/{created.Task.Id}",
            Task("Gas safety check", new(2026, 3, 1), MaintenanceStatus.Done, Recurrence.Yearly, actual: 110m))).Read<MaintenanceSaved>();
        Assert.Null(again.Next);
        Assert.Equal(110m, Assert.Single(await (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Read<List<LedgerDto>>()).Amount);
        Assert.Equal(2, (await (await c.GetAsync(url)).Read<List<MaintenanceDto>>()).Count);
        Assert.Single(await (await c.GetAsync($"{url}?open=true")).Read<List<MaintenanceDto>>());

        // Deleting the task deletes its expense.
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"{url}/{created.Task.Id}")).StatusCode);
        Assert.Empty(await (await c.GetAsync($"/api/v1/houses/{h.Id}/ledger")).Read<List<LedgerDto>>());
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
        Assert.Equal(0.0035, card.Yield);
        Assert.Equal(2, card.OpenTasks);
        Assert.Equal(1, card.OverdueTasks);
        Assert.Null(Assert.Single(s.Houses, x => x.Id == own.Id).OccupancyMonth);

        PortfolioSummary one = await (await c.GetAsync($"/api/v1/houses/{own.Id}/summary")).Read<PortfolioSummary>();
        Assert.Equal(1, one.HouseCount);
        Assert.Equal(30m, one.IncomeYtd);
        Assert.Null(one.OccupancyMonth);
        Assert.Empty(one.Upcoming);
    }

    [Theory]
    [InlineData("2026-03-01", Recurrence.Monthly, "2026-03-15", "2026-04-01")]
    [InlineData("2026-01-31", Recurrence.Monthly, "2026-01-31", "2026-02-28")]
    [InlineData("2025-06-01", Recurrence.Quarterly, "2026-03-15", "2026-06-01")]
    [InlineData("2024-03-01", Recurrence.Yearly, "2026-03-15", "2027-03-01")]
    public void The_next_due_day_is_the_first_step_after_the_task_was_done(string due, Recurrence r, string done, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            MaintenanceEndpoints.NextDue(DateOnly.Parse(due, System.Globalization.CultureInfo.InvariantCulture), r,
                DateOnly.Parse(done, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task The_OpenAPI_document_has_named_operations_and_string_enums()
    {
        HttpResponseMessage r = await api.As("crud-openapi").GetAsync("/openapi/crud.json");
        string json = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"listHouses\"", json, StringComparison.Ordinal);
        Assert.Contains("\"getPortfolioSummary\"", json, StringComparison.Ordinal);
        Assert.Contains("\"short-let\"", json, StringComparison.Ordinal);

        // FBMCP_CRUD_UPDATE_OPENAPI=1 refreshes the committed copy daph generates its client from.
        if (Environment.GetEnvironmentVariable("FBMCP_CRUD_UPDATE_OPENAPI") == "1")
        {
            string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/api"));
            Directory.CreateDirectory(dir);
            using JsonDocument doc = JsonDocument.Parse(json);
            await File.WriteAllTextAsync(Path.Combine(dir, "real-estate.openapi.json"),
                JsonSerializer.Serialize(doc, Indented) + "\n");
        }
    }
}
