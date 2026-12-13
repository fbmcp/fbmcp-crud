// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The portfolio figures and one house's figures. daph charts these; it never adds rows up itself.</summary>
internal static class SummaryEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/summary", Portfolio).WithTags("Summary").WithName("getPortfolioSummary");
        api.MapGet("/houses/{id:guid}/summary", OneHouse).WithTags("Summary").WithName("getHouseSummary");
    }

    /// <summary>All of the user's active houses. Archived houses are left out.</summary>
    private static async Task<Ok<PortfolioSummary>> Portfolio(ClaimsPrincipal user, Summaries summaries, CancellationToken ct) =>
        TypedResults.Ok(await summaries.BuildAsync(user.OwnerId(), null, ct));

    /// <summary>One house, archived or not.</summary>
    private static async Task<Results<Ok<PortfolioSummary>, NotFound>> OneHouse(
        Guid id, ClaimsPrincipal user, RealEstateDbContext db, Summaries summaries, CancellationToken ct)
    {
        if (!await db.Owns(user, id, ct))
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(await summaries.BuildAsync(user.OwnerId(), id, ct));
    }
}

/// <summary>
/// Adds up a user's houses. A booking's net amount is spread evenly over its nights, so a stay across two months
/// counts in both. Occupancy is booked nights over the nights of the short-let houses in scope.
/// A user's portfolio is small (at most <see cref="HouseEndpoints.MaxPerOwner"/> houses), so the window's rows
/// are read once and added up in memory.
/// </summary>
internal sealed class Summaries(RealEstateDbContext db, TimeProvider time)
{
    /// <summary>How far ahead the timeline looks.</summary>
    public const int UpcomingDays = 30;

    /// <summary>A task due within this many days is "due soon".</summary>
    public const int DueSoonDays = 14;

    public const int MaxUpcoming = 50;

    public async Task<PortfolioSummary> BuildAsync(string owner, Guid? houseId, CancellationToken ct)
    {
        DateOnly today = time.Today();
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        DateOnly windowStart = thisMonth.AddMonths(-11);
        DateOnly nextMonth = thisMonth.AddMonths(1);
        DateOnly horizon = today.AddDays(UpcomingDays);
        DateOnly readTo = horizon > nextMonth ? horizon : nextMonth;

        IQueryable<House> houses = db.Houses.AsNoTracking().Where(p => p.OwnerId == owner);
        houses = houseId is { } one ? houses.Where(p => p.Id == one) : houses.Where(p => !p.Archived);
        List<House> props = await houses.OrderBy(p => p.Name).ToListAsync(ct);
        List<Guid> ids = [.. props.Select(p => p.Id)];

        List<Booking> bookings = await db.Bookings.AsNoTracking()
            .Where(b => ids.Contains(b.HouseId) && b.Status != BookingStatus.Cancelled
                        && b.CheckOut > windowStart && b.CheckIn < readTo)
            .ToListAsync(ct);
        List<MaintenanceTask> open = await db.Maintenance.AsNoTracking()
            .Where(t => ids.Contains(t.HouseId)
                        && (t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress))
            .ToListAsync(ct);
        List<LedgerEntry> ledger = await db.Ledger.AsNoTracking()
            .Where(e => ids.Contains(e.HouseId) && e.Date >= windowStart && e.Date < nextMonth)
            .ToListAsync(ct);

        Dictionary<Guid, House> byId = props.ToDictionary(p => p.Id);
        // Per house and month: income, costs, booked nights.
        var income = new Dictionary<(Guid, DateOnly), decimal>();
        var costs = new Dictionary<(Guid, DateOnly), decimal>();
        var nights = new Dictionary<(Guid, DateOnly), int>();

        foreach (Booking b in bookings.Where(b => b.Status == BookingStatus.Confirmed && b.Nights > 0))
        {
            decimal perNight = (b.GrossAmount - b.Fees) / b.Nights;
            for (DateOnly d = b.CheckIn; d < b.CheckOut; d = d.AddDays(1))
            {
                if (d < windowStart || d >= nextMonth)
                {
                    continue;
                }
                var key = (b.HouseId, new DateOnly(d.Year, d.Month, 1));
                income[key] = income.GetValueOrDefault(key) + perNight;
                nights[key] = nights.GetValueOrDefault(key) + 1;
            }
        }
        foreach (LedgerEntry e in ledger)
        {
            var key = (e.HouseId, new DateOnly(e.Date.Year, e.Date.Month, 1));
            Dictionary<(Guid, DateOnly), decimal> into = e.Kind == LedgerKind.Income ? income : costs;
            into[key] = into.GetValueOrDefault(key) + e.Amount;
        }

        List<DateOnly> months = [.. Enumerable.Range(0, 12).Select(i => windowStart.AddMonths(i))];
        var shortLets = props.Where(p => p.RentalMode == RentalMode.ShortLet).Select(p => p.Id).ToHashSet();

        decimal Sum(Dictionary<(Guid, DateOnly), decimal> d, IEnumerable<Guid> who, IEnumerable<DateOnly> when) =>
            who.SelectMany(p => when.Select(m => d.GetValueOrDefault((p, m)))).Sum();

        double? Occupancy(IEnumerable<Guid> who, IEnumerable<DateOnly> when)
        {
            List<Guid> lets = [.. who.Where(shortLets.Contains)];
            if (lets.Count == 0)
            {
                return null;
            }
            List<DateOnly> ms = [.. when];
            int available = lets.Count * ms.Sum(m => m.AddMonths(1).DayNumber - m.DayNumber);
            int booked = lets.SelectMany(p => ms.Select(m => nights.GetValueOrDefault((p, m)))).Sum();
            return available == 0 ? null : Math.Round((double)booked / available, 4);
        }

        DateOnly[] current = [thisMonth];
        List<DateOnly> ytd = [.. months.Where(m => m.Year == today.Year)];

        List<UpcomingItem> upcoming = [];
        foreach (Booking b in bookings)
        {
            string name = byId[b.HouseId].Name;
            if (b.CheckIn >= today && b.CheckIn <= horizon)
            {
                upcoming.Add(new UpcomingItem(b.CheckIn, UpcomingKind.CheckIn, b.HouseId, name, b.Id, b.GuestName, false));
            }
            if (b.CheckOut >= today && b.CheckOut <= horizon)
            {
                upcoming.Add(new UpcomingItem(b.CheckOut, UpcomingKind.CheckOut, b.HouseId, name, b.Id, b.GuestName, false));
            }
        }
        foreach (MaintenanceTask t in open.Where(t => t.DueDate <= horizon))
        {
            upcoming.Add(new UpcomingItem(t.DueDate, UpcomingKind.Maintenance, t.HouseId, byId[t.HouseId].Name, t.Id, t.Title, t.DueDate < today));
        }
        upcoming = [.. upcoming.OrderBy(u => u.Date).ThenBy(u => u.Kind).ThenBy(u => u.HouseName, StringComparer.Ordinal)];

        List<HouseFigures> cards = [.. props.Select(p =>
        {
            Guid[] me = [p.Id];
            decimal net12 = Sum(income, me, months) - Sum(costs, me, months);
            return new HouseFigures(
                p.Id, p.Name, p.Postcode, p.RentalMode, p.Archived,
                Occupancy(me, current),
                Sum(income, me, current),
                Sum(income, me, ytd),
                Sum(income, me, ytd) - Sum(costs, me, ytd),
                net12,
                p.PurchasePrice is > 0m ? Math.Round((double)(net12 / p.PurchasePrice.Value), 4) : null,
                open.Count(t => t.HouseId == p.Id),
                open.Count(t => t.HouseId == p.Id && t.DueDate < today),
                upcoming.FirstOrDefault(u => u.HouseId == p.Id));
        })];

        return new PortfolioSummary(
            AsOf: today,
            HouseCount: props.Count,
            OccupancyMonth: Occupancy(ids, current),
            Occupancy12m: Occupancy(ids, months),
            IncomeMonth: Round(Sum(income, ids, current)),
            IncomeLastMonth: Round(Sum(income, ids, [thisMonth.AddMonths(-1)])),
            IncomeYtd: Round(Sum(income, ids, ytd)),
            CostsMonth: Round(Sum(costs, ids, current)),
            CostsYtd: Round(Sum(costs, ids, ytd)),
            NetYtd: Round(Sum(income, ids, ytd) - Sum(costs, ids, ytd)),
            OverdueTasks: open.Count(t => t.DueDate < today),
            DueSoonTasks: open.Count(t => t.DueDate >= today && t.DueDate <= today.AddDays(DueSoonDays)),
            CheckInsWeek: bookings.Count(b => b.CheckIn >= today && b.CheckIn < today.AddDays(7)),
            Months: [.. months.Select(m =>
            {
                decimal inc = Sum(income, ids, [m]);
                decimal cost = Sum(costs, ids, [m]);
                return new MonthFigures(m.ToString("yyyy-MM", CultureInfo.InvariantCulture), Round(inc), Round(cost), Round(inc - cost), Occupancy(ids, [m]));
            })],
            Upcoming: [.. upcoming.Take(MaxUpcoming)],
            Houses: [.. cards.Select(c => c with
            {
                IncomeMonth = Round(c.IncomeMonth), IncomeYtd = Round(c.IncomeYtd), NetYtd = Round(c.NetYtd), Net12m = Round(c.Net12m),
            })]);
    }

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
