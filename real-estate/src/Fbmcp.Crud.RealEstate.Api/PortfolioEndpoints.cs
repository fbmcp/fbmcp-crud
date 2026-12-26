// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The tasks, tenancies and money of all of a user's active houses at once. Changes go through each house.</summary>
internal static class PortfolioEndpoints
{
    /// <summary>The longest period money is added up for: a leap year.</summary>
    public const int MaxDays = 366;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/maintenance", Tasks).WithTags("Maintenance").WithName("listAllMaintenance");
        api.MapGet("/tenancies", Tenancies).WithTags("Tenancies").WithName("listAllTenancies");
        api.MapGet("/people", People).WithTags("Summary").WithName("listPeople");
        api.MapGet("/ledger", Ledger).WithTags("Ledger").WithName("listAllLedger");
        api.MapGet("/money", Money).WithTags("Summary").WithName("getMoney");
    }

    private static IQueryable<House> Active(RealEstateDbContext db, ClaimsPrincipal user)
    {
        string owner = user.OwnerId();
        return db.Houses.AsNoTracking().Where(h => h.OwnerId == owner && !h.Archived);
    }

    private static Task<List<Guid>> ActiveIds(RealEstateDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        Active(db, user).Select(h => h.Id).ToListAsync(ct);

    /// <summary>The open tasks, the first due first.</summary>
    /// <param name="doneSince">Also the tasks that were done on or after this day.</param>
    private static async Task<Ok<List<MaintenanceDto>>> Tasks(
        DateOnly? doneSince, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        List<Guid> ids = await ActiveIds(db, user, ct);
        List<MaintenanceTask> rows = await db.Maintenance.AsNoTracking()
            .Where(t => ids.Contains(t.HouseId)
                        && (t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress
                            || (t.Status == MaintenanceStatus.Done && t.CompletedOn >= doneSince)))
            .OrderBy(t => t.DueDate).ThenBy(t => t.Title).ThenBy(t => t.Id).ToListAsync(ct);
        DateOnly today = time.Today();
        return TypedResults.Ok(rows.Select(t => t.Dto(today)).ToList());
    }

    /// <summary>Every tenancy with its rents, the latest first.</summary>
    private static async Task<Ok<List<TenancyDto>>> Tenancies(
        ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        List<Guid> ids = await ActiveIds(db, user, ct);
        List<Tenancy> rows = await db.Tenancies.AsNoTracking().Where(t => ids.Contains(t.HouseId))
            .OrderByDescending(t => t.StartsOn).ThenBy(t => t.Id).ToListAsync(ct);
        ILookup<Guid, LedgerEntry> paid = await db.PaidRents(ids, ct);
        return TypedResults.Ok(rows.Select(t => TenancyEndpoints.Dto(t, paid[t.Id], time.Today())).ToList());
    }

    /// <summary>
    /// Every guest and tenant with their stay, the latest first: what a search by name needs. It takes no name, so none
    /// is ever in an address or a log.
    /// </summary>
    private static async Task<Ok<List<PersonDto>>> People(ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        List<Guid> ids = await ActiveIds(db, user, ct);
        List<PersonDto> guests = await db.Bookings.AsNoTracking().Where(b => ids.Contains(b.HouseId))
            .Select(b => new PersonDto(b.Id, StayKind.Booking, b.HouseId, b.GuestName, b.CheckIn, b.CheckOut, b.Status == BookingStatus.Cancelled))
            .ToListAsync(ct);
        List<PersonDto> tenants = await db.Tenancies.AsNoTracking().Where(t => ids.Contains(t.HouseId))
            .Select(t => new PersonDto(t.Id, StayKind.Tenancy, t.HouseId, t.TenantName, t.StartsOn, t.EndsOn, false)).ToListAsync(ct);
        return TypedResults.Ok(guests.Concat(tenants).OrderByDescending(p => p.From).ThenBy(p => p.Id).ToList());
    }

    /// <summary>The ledger of a period of at most 366 days, the newest first. Bookings are not in it.</summary>
    /// <param name="from">From this day, included.</param>
    /// <param name="to">Before this day.</param>
    private static async Task<Results<Ok<List<LedgerDto>>, ValidationProblem>> Ledger(
        DateOnly from, DateOnly to, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        Checks checks = Period(from, to);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        List<Guid> ids = await ActiveIds(db, user, ct);
        List<LedgerEntry> rows = await db.Ledger.AsNoTracking()
            .Where(e => ids.Contains(e.HouseId) && e.Date >= from && e.Date < to)
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(e => e.Dto()).ToList());
    }

    /// <summary>
    /// The money of a period of at most 366 days, once per currency, the one of most houses first. It is counted as in
    /// the summary: a booking's net amount by its nights, everything else on its day in the ledger.
    /// </summary>
    /// <param name="from">From this day, included.</param>
    /// <param name="to">Before this day.</param>
    private static async Task<Results<Ok<IReadOnlyList<CurrencyMoney>>, ValidationProblem>> Money(
        DateOnly from, DateOnly to, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        Checks checks = Period(from, to);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        List<House> houses = await Active(db, user).OrderBy(h => h.Name).ThenBy(h => h.Id).ToListAsync(ct);
        Dictionary<Guid, House> byId = houses.ToDictionary(h => h.Id);
        List<Guid> ids = [.. byId.Keys];
        List<Booking> bookings = await db.Bookings.AsNoTracking()
            .Where(b => ids.Contains(b.HouseId) && b.Status == BookingStatus.Confirmed && b.CheckOut > from && b.CheckIn < to)
            .ToListAsync(ct);

        // One line per amount; a booking has no category.
        List<Line> lines = [.. (await db.Ledger.AsNoTracking()
                .Where(e => ids.Contains(e.HouseId) && e.Date >= from && e.Date < to).ToListAsync(ct))
            .Select(e => new Line(e.HouseId, MonthOf(e.Date), e.Kind, e.Category, e.Amount))];
        foreach (Booking b in bookings.Where(b => b.Nights > 0))
        {
            decimal perNight = b.PerNight(byId[b.HouseId]);
            for (DateOnly d = b.CheckIn < from ? from : b.CheckIn; d < b.CheckOut && d < to; d = d.AddDays(1))
            {
                lines.Add(new Line(b.HouseId, MonthOf(d), LedgerKind.Income, null, perNight));
            }
        }

        List<DateOnly> months = [];
        for (DateOnly m = MonthOf(from); m < to; m = m.AddMonths(1))
        {
            months.Add(m);
        }
        return TypedResults.Ok<IReadOnlyList<CurrencyMoney>>([.. houses.GroupBy(h => h.Currency, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                List<Line> mine = [.. lines.Where(l => byId[l.HouseId].Currency == g.Key)];
                ILookup<DateOnly, Line> byMonth = mine.ToLookup(l => l.Month);
                ILookup<Guid, Line> byHouse = mine.ToLookup(l => l.HouseId);
                return new CurrencyMoney(
                    g.Key, Sum(mine, LedgerKind.Income), Sum(mine, LedgerKind.Expense), Net(mine),
                    [.. months.Select(m => new MonthFigures(m.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                        Sum(byMonth[m], LedgerKind.Income), Sum(byMonth[m], LedgerKind.Expense), Net(byMonth[m]), null))],
                    Parts(mine, LedgerKind.Income), Parts(mine, LedgerKind.Expense),
                    [.. g.Select(h => new HouseMoney(h.Id, h.Name,
                        Sum(byHouse[h.Id], LedgerKind.Income), Sum(byHouse[h.Id], LedgerKind.Expense), Net(byHouse[h.Id])))]);
            })]);
    }

    private sealed record Line(Guid HouseId, DateOnly Month, LedgerKind Kind, LedgerCategory? Category, decimal Amount);

    /// <summary>What a kind is made of, the largest first.</summary>
    private static IReadOnlyList<MoneyPart> Parts(IEnumerable<Line> lines, LedgerKind kind) =>
        [.. lines.Where(l => l.Kind == kind).GroupBy(l => l.Category)
            .Select(g => new MoneyPart(g.Key, Round(g.Sum(l => l.Amount)))).Where(p => p.Amount != 0m)
            .OrderByDescending(p => p.Amount).ThenBy(p => p.Category)];

    private static decimal Sum(IEnumerable<Line> lines, LedgerKind kind) => Round(lines.Where(l => l.Kind == kind).Sum(l => l.Amount));

    private static decimal Net(IEnumerable<Line> lines) => Round(lines.Sum(l => l.Kind == LedgerKind.Income ? l.Amount : -l.Amount));

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    private static DateOnly MonthOf(DateOnly d) => new(d.Year, d.Month, 1);

    private static Checks Period(DateOnly from, DateOnly to) => new Checks()
        .That(to > from && to.DayNumber - from.DayNumber <= MaxDays, "to", $"Ask for 1 to {MaxDays} days.");
}
