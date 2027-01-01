// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The tasks, tenancies and money of all of a user's active houses at once. Changes go through each house.</summary>
internal sealed class PortfolioService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    /// <summary>The longest period money is added up for: a leap year.</summary>
    public const int MaxDays = 366;

    private IQueryable<House> Active(Caller caller, HouseAction action) =>
        access.Houses(caller, action).AsNoTracking().Where(h => !h.Archived);

    private Task<List<Guid>> ActiveIds(Caller caller, HouseAction action, CancellationToken ct) =>
        Active(caller, action).Select(h => h.Id).ToListAsync(ct);

    public async Task<List<MaintenanceDto>> TasksAsync(Caller caller, DateOnly? doneSince, CancellationToken ct)
    {
        List<Guid> ids = await ActiveIds(caller, HouseAction.ReadTasks, ct);
        List<MaintenanceTask> rows = await db.Maintenance.AsNoTracking()
            .Where(t => ids.Contains(t.HouseId)
                        && (t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress
                            || (t.Status == MaintenanceStatus.Done && t.CompletedOn >= doneSince)))
            .OrderBy(t => t.DueDate).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        DateOnly today = time.Today();
        Dictionary<string, string> names = await db.NamesAsync(caller, ct);
        return rows.Select(t => t.Dto(today, names)).ToList();
    }

    public async Task<List<TenancyDto>> TenanciesAsync(Caller caller, CancellationToken ct)
    {
        List<Guid> ids = await ActiveIds(caller, HouseAction.ReadStays, ct);
        List<Tenancy> rows = await db.Tenancies.AsNoTracking().Where(t => ids.Contains(t.HouseId))
            .OrderByDescending(t => t.StartsOn).ThenBy(t => t.Id).ToListAsync(ct);
        ILookup<Guid, LedgerEntry> paid = await db.PaidRents(ids, ct);
        return rows.Select(t => Rents.Dto(t, paid[t.Id], time.Today())).ToList();
    }

    public async Task<List<PersonDto>> PeopleAsync(Caller caller, CancellationToken ct)
    {
        List<Guid> ids = await ActiveIds(caller, HouseAction.ReadStays, ct);
        List<Booking> bookings = await db.Bookings.AsNoTracking().Where(b => ids.Contains(b.HouseId) && b.ForgottenAt == null).ToListAsync(ct);
        List<Tenancy> tenancies = await db.Tenancies.AsNoTracking().Where(t => ids.Contains(t.HouseId) && t.ForgottenAt == null).ToListAsync(ct);
        return bookings.Select(b => new PersonDto(b.Id, StayKind.Booking, b.HouseId, b.Guest, b.CheckIn, b.CheckOut, b.Status == BookingStatus.Cancelled))
            .Concat(tenancies.Select(t => new PersonDto(t.Id, StayKind.Tenancy, t.HouseId, t.Tenant, t.StartsOn, t.EndsOn, false)))
            .OrderByDescending(p => p.From).ThenBy(p => p.Id).ToList();
    }

    public async Task<Outcome<List<LedgerDto>>> LedgerAsync(Caller caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Checks checks = Period(from, to);
        if (!checks.Ok)
        {
            return checks;
        }
        List<Guid> ids = await ActiveIds(caller, HouseAction.ReadMoney, ct);
        List<LedgerEntry> rows = await db.Ledger.AsNoTracking()
            .Where(e => ids.Contains(e.HouseId) && e.Date >= from && e.Date < to)
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct);
        return rows.Select(e => e.Dto()).ToList();
    }

    public async Task<Outcome<List<CurrencyMoney>>> MoneyAsync(Caller caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Checks checks = Period(from, to);
        if (!checks.Ok)
        {
            return checks;
        }
        List<House> houses = await Active(caller, HouseAction.ReadMoney).OrderBy(h => h.Name).ThenBy(h => h.Id).ToListAsync(ct);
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
        return houses.GroupBy(h => h.Currency, StringComparer.Ordinal)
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
            }).ToList();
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
