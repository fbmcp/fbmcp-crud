// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api.Reviews;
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
    /// <param name="currency">The currency of the money figures; absent: the one with the most houses.</param>
    private static async Task<Ok<PortfolioSummary>> Portfolio(string? currency, ClaimsPrincipal user, Summaries summaries, CancellationToken ct) =>
        TypedResults.Ok(await summaries.BuildAsync(user.OwnerId(), null, currency, ct));

    /// <summary>One house, archived or not.</summary>
    private static async Task<Results<Ok<PortfolioSummary>, NotFound>> OneHouse(
        Guid id, ClaimsPrincipal user, RealEstateDbContext db, Summaries summaries, CancellationToken ct)
    {
        if (!await db.Owns(user, id, ct))
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(await summaries.BuildAsync(user.OwnerId(), id, null, ct));
    }
}

/// <summary>
/// Adds up a user's houses. A booking's net amount is spread evenly over its nights, so a stay across two months
/// counts in both. A tenancy's rent counts when its ledger entry says it was paid. Occupancy is let nights over the nights of the short-let houses in scope.
/// A user's portfolio is small (at most <see cref="HouseEndpoints.MaxPerOwner"/> houses), so the window's rows
/// are read once and added up in memory.
/// </summary>
internal sealed class Summaries(RealEstateDbContext db, TimeProvider time)
{
    /// <summary>How far ahead the timeline looks.</summary>
    public const int UpcomingDays = 30;

    /// <summary>A task due within this many days is "due soon".</summary>
    public const int DueSoonDays = 14;

    public async Task<PortfolioSummary> BuildAsync(string owner, Guid? houseId, string? currency, CancellationToken ct)
    {
        DateOnly today = time.Today();
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        DateOnly windowStart = thisMonth.AddMonths(-11);
        // The return is of full months only, so it reads one month further back and leaves this one out.
        DateOnly roiStart = thisMonth.AddMonths(-12);
        DateOnly nextMonth = thisMonth.AddMonths(1);
        DateOnly horizon = today.AddDays(UpcomingDays);
        DateOnly readTo = horizon > nextMonth ? horizon : nextMonth;

        IQueryable<House> houses = db.Houses.AsNoTracking().Where(p => p.OwnerId == owner);
        houses = houseId is { } one ? houses.Where(p => p.Id == one) : houses.Where(p => !p.Archived);
        List<House> props = await houses.OrderBy(p => p.Name).ToListAsync(ct);
        List<Guid> ids = [.. props.Select(p => p.Id)];
        string[] currencies = [.. props.GroupBy(p => p.Currency, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key)];
        string? money = currencies.Contains(currency, StringComparer.Ordinal) ? currency : currencies.FirstOrDefault();
        List<Guid> paid = [.. props.Where(p => p.Currency == money).Select(p => p.Id)];

        List<Booking> bookings = await db.Bookings.AsNoTracking()
            .Where(b => ids.Contains(b.HouseId) && b.Status != BookingStatus.Cancelled
                        && b.CheckOut > roiStart && b.CheckIn < readTo)
            .ToListAsync(ct);
        List<MaintenanceTask> open = await db.Maintenance.AsNoTracking()
            .Where(t => ids.Contains(t.HouseId)
                        && (t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress))
            .ToListAsync(ct);
        List<Tenancy> lets = await db.Tenancies.AsNoTracking().Where(t => ids.Contains(t.HouseId)).ToListAsync(ct);
        ILookup<Guid, LedgerEntry> paidRents = await db.PaidRents(ids, ct);
        List<LedgerEntry> ledger = await db.Ledger.AsNoTracking()
            .Where(e => ids.Contains(e.HouseId) && e.Date >= roiStart && e.Date < nextMonth)
            .ToListAsync(ct);

        Dictionary<Guid, int> requests = await db.ChannelRequests.Where(r => ids.Contains(r.HouseId))
            .GroupBy(r => r.HouseId).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        Dictionary<Guid, int> twice = await db.DoubleBookings().Where(b => ids.Contains(b.HouseId) && b.CheckOut > today)
            .GroupBy(b => b.HouseId).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        HashSet<Guid> problems = [.. await db.Channels.Where(c => ids.Contains(c.HouseId)
                && (c.SendError != null || c.ReceiveError != null
                    || db.ChannelAccounts.Any(a => a.HouseId == c.HouseId && a.Active && (a.WrongAmount || a.Error != null))))
            .Select(c => c.HouseId).ToListAsync(ct)];

        DateTimeOffset now = time.GetUtcNow();
        Dictionary<Guid, int> urgent = await db.Reviews.OpenUrgent(now).Where(r => ids.Contains(r.HouseId))
            .GroupBy(r => r.HouseId).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        Dictionary<Guid, int> replies = await db.Reviews.ReplyReady(now).Where(r => ids.Contains(r.HouseId))
            .GroupBy(r => r.HouseId).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        ILookup<Guid, string> repeating = (await db.CountTopicsAsync(ids, now, ct))
            .Where(t => t is { Label: ReviewLabel.KeepsComingUp, HasTask: false }).ToLookup(t => t.HouseId, t => t.Topic);

        Dictionary<Guid, House> byId = props.ToDictionary(p => p.Id);
        Dictionary<Guid, DateOnly> firstRecord = await FirstRecordsAsync(ids, ct);
        // Per house and month: income, costs, the mortgage's part of the costs, booked nights.
        var income = new Dictionary<(Guid, DateOnly), decimal>();
        var costs = new Dictionary<(Guid, DateOnly), decimal>();
        var mortgage = new Dictionary<(Guid, DateOnly), decimal>();
        var nights = new Dictionary<(Guid, DateOnly), int>();
        // A night that was sold twice is still one night.
        var heldNights = new HashSet<(Guid, DateOnly)>();

        foreach (Booking b in bookings.Where(b => b.Status == BookingStatus.Confirmed && b.Nights > 0))
        {
            decimal perNight = b.PerNight(byId[b.HouseId]);
            for (DateOnly d = b.CheckIn; d < b.CheckOut; d = d.AddDays(1))
            {
                if (d < roiStart || d >= nextMonth)
                {
                    continue;
                }
                var key = (b.HouseId, new DateOnly(d.Year, d.Month, 1));
                income[key] = income.GetValueOrDefault(key) + perNight;
                if (heldNights.Add((b.HouseId, d)))
                {
                    nights[key] = nights.GetValueOrDefault(key) + 1;
                }
            }
        }
        foreach (Tenancy t in lets)
        {
            DateOnly last = t.EndsOn < nextMonth ? t.EndsOn.Value : nextMonth;
            for (DateOnly d = t.StartsOn > roiStart ? t.StartsOn : roiStart; d < last; d = d.AddDays(1))
            {
                var key = (t.HouseId, new DateOnly(d.Year, d.Month, 1));
                if (heldNights.Add((t.HouseId, d)))
                {
                    nights[key] = nights.GetValueOrDefault(key) + 1;
                }
            }
        }
        foreach (LedgerEntry e in ledger)
        {
            var key = (e.HouseId, new DateOnly(e.Date.Year, e.Date.Month, 1));
            Dictionary<(Guid, DateOnly), decimal> into = e.Kind == LedgerKind.Income ? income : costs;
            into[key] = into.GetValueOrDefault(key) + e.Amount;
            if (e is { Kind: LedgerKind.Expense, Category: LedgerCategory.Mortgage })
            {
                mortgage[key] = mortgage.GetValueOrDefault(key) + e.Amount;
            }
        }

        List<DateOnly> months = [.. Enumerable.Range(0, 12).Select(i => windowStart.AddMonths(i))];
        var shortLets = props.Where(p => p.RentalMode == RentalMode.ShortLet).Select(p => p.Id).ToHashSet();

        decimal Sum(Dictionary<(Guid, DateOnly), decimal> d, IEnumerable<Guid> who, IEnumerable<DateOnly> when) =>
            who.SelectMany(p => when.Select(m => d.GetValueOrDefault((p, m)))).Sum();

        double? Occupancy(IEnumerable<Guid> who, IEnumerable<DateOnly> when)
        {
            List<Guid> counted = [.. who.Where(shortLets.Contains)];
            if (counted.Count == 0)
            {
                return null;
            }
            List<DateOnly> ms = [.. when];
            int available = counted.Count * ms.Sum(m => m.AddMonths(1).DayNumber - m.DayNumber);
            int booked = counted.SelectMany(p => ms.Select(m => nights.GetValueOrDefault((p, m)))).Sum();
            return available == 0 ? null : Math.Round((double)booked / available, 4);
        }

        List<DateOnly> fullMonths = [.. Enumerable.Range(0, 12).Select(i => roiStart.AddMonths(i))];

        // The first record must fall in the first of the 12 months or before it: a part of a year is not a year's return.
        bool HasRoi(House p) =>
            p.RentalMode != RentalMode.OwnUse && p.PurchasePrice is > 0m
            && firstRecord.TryGetValue(p.Id, out DateOnly first) && first < windowStart
            && Sum(income, [p.Id], fullMonths) > 0m;

        RoiFigures? Roi(IEnumerable<House> who)
        {
            List<House> counted = [.. who.Where(HasRoi)];
            if (counted.Count == 0)
            {
                return null;
            }
            List<Guid> them = [.. counted.Select(p => p.Id)];
            decimal price = counted.Sum(p => p.PurchasePrice!.Value);
            decimal paidOff = Sum(mortgage, them, fullMonths);
            decimal earned = Sum(income, them, fullMonths);
            decimal spent = Sum(costs, them, fullMonths) - paidOff;
            return new RoiFigures(Round(earned), Round(spent), Round(earned - spent), price,
                Math.Round((double)((earned - spent) / price), 4), Round(paidOff), counted.Count);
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
        foreach (Tenancy t in lets)
        {
            string name = byId[t.HouseId].Name;
            if (t.StartsOn >= today && t.StartsOn <= horizon)
            {
                upcoming.Add(new UpcomingItem(t.StartsOn, UpcomingKind.MoveIn, t.HouseId, name, t.Id, t.TenantName, false));
            }
            if (t.EndsOn >= today && t.EndsOn <= horizon)
            {
                upcoming.Add(new UpcomingItem(t.EndsOn.Value, UpcomingKind.MoveOut, t.HouseId, name, t.Id, t.TenantName, false));
            }
            upcoming.AddRange(TenancyEndpoints.Rents(t, paidRents[t.Id], today)
                .Where(r => r.PaidOn is null && r.DueOn <= horizon)
                .Select(r => new UpcomingItem(r.DueOn, UpcomingKind.Rent, t.HouseId, name, t.Id, t.TenantName, r.Overdue)));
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
                Roi([p]),
                open.Count(t => t.HouseId == p.Id),
                open.Count(t => t.HouseId == p.Id && t.DueDate < today),
                upcoming.FirstOrDefault(u => u.HouseId == p.Id),
                p.Currency, p.PlaceId,
                requests.GetValueOrDefault(p.Id), twice.GetValueOrDefault(p.Id), problems.Contains(p.Id),
                urgent.GetValueOrDefault(p.Id), [.. repeating[p.Id]], replies.GetValueOrDefault(p.Id));
        })];

        return new PortfolioSummary(
            AsOf: today,
            HouseCount: props.Count,
            OccupancyMonth: Occupancy(ids, current),
            Occupancy12m: Occupancy(ids, months),
            IncomeMonth: Round(Sum(income, paid, current)),
            IncomeLastMonth: Round(Sum(income, paid, [thisMonth.AddMonths(-1)])),
            IncomeYtd: Round(Sum(income, paid, ytd)),
            CostsMonth: Round(Sum(costs, paid, current)),
            CostsYtd: Round(Sum(costs, paid, ytd)),
            NetYtd: Round(Sum(income, paid, ytd) - Sum(costs, paid, ytd)),
            OverdueTasks: open.Count(t => t.DueDate < today),
            DueSoonTasks: open.Count(t => t.DueDate >= today && t.DueDate <= today.AddDays(DueSoonDays)),
            CheckInsWeek: bookings.Count(b => b.CheckIn >= today && b.CheckIn < today.AddDays(7)),
            Months: [.. months.Select(m =>
            {
                decimal inc = Sum(income, paid, [m]);
                decimal cost = Sum(costs, paid, [m]);
                return new MonthFigures(m.ToString("yyyy-MM", CultureInfo.InvariantCulture), Round(inc), Round(cost), Round(inc - cost), Occupancy(ids, [m]));
            })],
            Upcoming: upcoming,
            Houses: [.. cards.Select(c => c with
            {
                IncomeMonth = Round(c.IncomeMonth), IncomeYtd = Round(c.IncomeYtd), NetYtd = Round(c.NetYtd), Net12m = Round(c.Net12m),
            })],
            Currency: money,
            Currencies: currencies,
            Roi: Roi(props.Where(p => p.Currency == money)));
    }

    /// <summary>The day of each house's first confirmed booking or ledger entry.</summary>
    private async Task<Dictionary<Guid, DateOnly>> FirstRecordsAsync(List<Guid> ids, CancellationToken ct)
    {
        var stays = await db.Bookings.Where(b => ids.Contains(b.HouseId) && b.Status == BookingStatus.Confirmed)
            .GroupBy(b => b.HouseId).Select(g => new { g.Key, First = g.Min(b => b.CheckIn) }).ToListAsync(ct);
        var entries = await db.Ledger.Where(e => ids.Contains(e.HouseId))
            .GroupBy(e => e.HouseId).Select(g => new { g.Key, First = g.Min(e => e.Date) }).ToListAsync(ct);
        return stays.Concat(entries).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Min(x => x.First));
    }

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
