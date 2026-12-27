// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Sends one house's changed nights and prices, as they are at that moment. What fails stays in the queue and is tried
/// again, later each time, until it works. Taken nights close at once; a night opens only right after all bookings were
/// read, because it may already be booked there.
/// </summary>
internal sealed partial class ChannelSender(
    RealEstateDbContext db, ChannexClient channex, ChannelClaims claims, TimeProvider time, ILogger<ChannelSender> log)
{
    /// <summary>Channex takes 10 calls a minute for each property and kind.</summary>
    public const int PerMinute = 10;

    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    /// <summary>Sends for the next house on the waiting list. False: nothing can be sent now.</summary>
    public async Task<bool> SendNextAsync(CancellationToken ct)
    {
        if (await claims.TakeAsync(ct) is not { } house)
        {
            return false;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ChannelClaims.GiveUp);
        try
        {
            await SendAsync(house, limit.Token);
            return true;
        }
        catch (ChannexException e) when (e.NotSent)
        {
            // The calls are used up for all houses. This one keeps its place.
            return false;
        }
        finally
        {
            await claims.FreeAsync(house);
        }
    }

    private async Task SendAsync(Guid houseId, CancellationToken ct)
    {
        if (await PrepareAsync(houseId, ct) is not { } link)
        {
            return;
        }
        if (link.LiveAt is null && link.State == ChannelLinkState.Open)
        {
            // Nothing is for sale before its price is known there.
            Outcome prices = await SendAsync(link, ChannelChangeKind.Prices, false, ct);
            await SendAsync(link, ChannelChangeKind.Nights, prices == Outcome.Waiting, ct);
            if (prices == Outcome.Waiting)
            {
                // The nights are due again together with the prices they wait for.
                DateTimeOffset? then = await db.ChannelChanges.Where(c => c.HouseId == houseId && c.Kind == ChannelChangeKind.Prices).MinAsync(c => c.RetryAt, ct);
                await db.ChannelChanges.Where(c => c.HouseId == houseId && c.NeedsReading).ExecuteUpdateAsync(u => u.SetProperty(c => c.RetryAt, then), ct);
            }
            return;
        }
        // Taken nights go first, and a price that is refused does not hold them back.
        await SendAsync(link, ChannelChangeKind.Nights, false, ct);
        await SendAsync(link, ChannelChangeKind.Prices, false, ct);
    }

    /// <summary>Makes the house's place at Channex, or updates its details. Null: it is not ready to be sent to.</summary>
    private async Task<ChannelLink?> PrepareAsync(Guid houseId, CancellationToken ct)
    {
        ChannelLink? link = await db.Channels.AsNoTracking().Include(c => c.House).FirstOrDefaultAsync(c => c.HouseId == houseId, ct);
        if (link is null)
        {
            return null;
        }
        bool ready = link.RatePlanId is not null;
        if (link.State == ChannelLinkState.Closed || (ready && !link.DetailsChanged))
        {
            return ready ? link : null;
        }
        if (link.RetryAt > time.GetUtcNow())
        {
            return ready ? link : null;
        }
        House h = link.House!;
        IQueryable<ChannelLink> row = db.Channels.Where(c => c.HouseId == houseId);
        try
        {
            // Each id is saved at once, so a try that breaks off goes on from there and makes nothing twice.
            if (link.PropertyId is null)
            {
                string id = await channex.CreateAsync("properties", "property", ChannelHouse.Property(h), ct);
                await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.PropertyId, id), CancellationToken.None);
                link.PropertyId = id;
            }
            else if (link.DetailsChanged)
            {
                // Cleared first: a change made during the call sets it again.
                await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.DetailsChanged, false), ct);
                h = await db.Houses.AsNoTracking().FirstAsync(x => x.Id == houseId, ct);
                try
                {
                    await channex.UpdatePropertyAsync(link.PropertyId, ChannelHouse.Property(h), ct);
                }
                catch
                {
                    await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.DetailsChanged, true), CancellationToken.None);
                    throw;
                }
            }
            if (link.RoomTypeId is null)
            {
                string id = await channex.CreateAsync("room_types", "room_type", ChannelHouse.RoomType(h, link.PropertyId), ct);
                await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.RoomTypeId, id), CancellationToken.None);
                link.RoomTypeId = id;
            }
            if (link.RatePlanId is null)
            {
                string id = await channex.CreateAsync("rate_plans", "rate_plan", ChannelHouse.RatePlan(h, link.PropertyId, link.RoomTypeId), ct);
                await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.RatePlanId, id), CancellationToken.None);
                link.RatePlanId = id;
            }
            await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.Attempts, 0).SetProperty(c => c.RetryAt, (DateTimeOffset?)null), ct);
            await ClearErrorAsync(houseId, ct);
            return link;
        }
        catch (ChannexException e) when (!e.NotSent)
        {
            DateTimeOffset retry = time.GetUtcNow() + Wait(link.Attempts, e);
            await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.Attempts, c => c.Attempts + 1)
                .SetProperty(c => c.RetryAt, retry).SetProperty(c => c.SendError, Short(e.Message)), CancellationToken.None);
            LogFailed(log, e, "details", houseId, retry);
            return ready ? link : null;
        }
    }

    private enum Outcome { Nothing, Sent, Waiting }

    /// <param name="noOpening">No night may open yet, for a reason the caller has.</param>
    private async Task<Outcome> SendAsync(ChannelLink link, ChannelChangeKind kind, bool noOpening, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        bool nights = kind == ChannelChangeKind.Nights;
        IQueryable<ChannelChange> queue = db.ChannelChanges.Where(c => c.HouseId == link.HouseId && c.Kind == kind);
        List<ChannelChange> rows;
        JsonArray values;
        List<long> opening = [];
        await using (IDbContextTransaction tx = await db.LockCalendar(link.HouseId, ct))
        {
            // The lock makes sure that a change in the queue can also be read. It is let go before the call.
            rows = await queue.AsNoTracking().ToListAsync(ct);
            if (rows.Count == 0)
            {
                return Outcome.Nothing;
            }
            bool mayOpen = nights && !noOpening && await MayOpenAsync(link.HouseId, rows, ct);
            // Rows that only open nights are due once those may open. A price or another change must not send them before.
            if (!rows.Exists(r => (r.RetryAt is null || r.RetryAt <= now) && (!r.NeedsReading || mayOpen)))
            {
                return Outcome.Waiting;
            }
            values = nights ? await NightsAsync(link, rows, now, mayOpen, opening, ct) : await PricesAsync(link, rows, now, ct);
            await tx.CommitAsync(ct);
        }
        List<long> ids = [.. rows.Select(r => r.Id)];
        IQueryable<ChannelChange> read = db.ChannelChanges.Where(c => ids.Contains(c.Id));
        bool opens = nights && values.Any(v => v!["availability"]!.GetValue<int>() > 0);
        if (values.Count > 0)
        {
            if (await BlockedAsync(link.HouseId, nights, now, ct) is { } free)
            {
                await read.ExecuteUpdateAsync(u => u.SetProperty(c => c.RetryAt, free), ct);
                return Outcome.Waiting;
            }
            try
            {
                string endpoint = nights ? "availability" : "restrictions";
                int ranges = values.Count;
                IReadOnlyList<string> tasks = await channex.PushAsync(endpoint, values, rows.TrueForAll(r => r.Routine), ct);
                LogSent(log, endpoint, link.HouseId, ranges, string.Join(", ", tasks));
            }
            catch (ChannexException e) when (!e.NotSent)
            {
                DateTimeOffset retry = now + Wait(rows.Max(r => r.Attempts), e);
                if (e.RetryAfter is not null)
                {
                    await db.Channels.Where(c => c.HouseId == link.HouseId).ExecuteUpdateAsync(u => u
                        .SetProperty(c => c.NightsBlockedUntil, c => nights ? retry : c.NightsBlockedUntil)
                        .SetProperty(c => c.PricesBlockedUntil, c => nights ? c.PricesBlockedUntil : retry), CancellationToken.None);
                }
                await read.ExecuteUpdateAsync(u => u.SetProperty(c => c.Attempts, c => c.Attempts + 1).SetProperty(c => c.RetryAt, retry), CancellationToken.None);
                await db.Channels.Where(c => c.HouseId == link.HouseId)
                    .ExecuteUpdateAsync(u => u.SetProperty(c => c.SendError, Short(e.Message)), CancellationToken.None);
                LogFailed(log, e, kind.ToString(), link.HouseId, retry);
                return Outcome.Waiting;
            }
        }
        // Only what was read above: a change made during the call has its own row and is sent next.
        await read.Where(c => !opening.Contains(c.Id)).ExecuteDeleteAsync(CancellationToken.None);
        await read.ExecuteUpdateAsync(
            u => u.SetProperty(c => c.NeedsReading, true).SetProperty(c => c.Attempts, 0).SetProperty(c => c.RetryAt, (DateTimeOffset?)null), CancellationToken.None);
        DateTimeOffset sent = time.GetUtcNow();
        if (values.Count > 0)
        {
            await db.Channels.Where(c => c.HouseId == link.HouseId)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.LastSentAt, sent), CancellationToken.None);
        }
        if (opening.Count > 0)
        {
            return Outcome.Waiting;
        }
        if (nights)
        {
            await db.Channels.Where(c => c.HouseId == link.HouseId && c.State == ChannelLinkState.Open && c.LiveAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.LiveAt, sent), CancellationToken.None);
        }
        if (opens)
        {
            // A guest may have booked between the reading and this. The next reading closes that night again.
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.OpenedAt, sent), CancellationToken.None);
        }
        await ClearErrorAsync(link.HouseId, ct);
        return Outcome.Sent;
    }

    private async Task<bool> MayOpenAsync(Guid house, List<ChannelChange> rows, CancellationToken ct)
    {
        long upTo = await claims.OpenUpToAsync(ct);
        return rows.TrueForAll(r => r.Id <= upTo) && await db.Channels.AnyAsync(c => c.HouseId == house && c.ReceiveError == null, ct);
    }

    /// <summary>Counts a call of this house. Null: it may go out now; otherwise, when to try again.</summary>
    private async Task<DateTimeOffset?> BlockedAsync(Guid house, bool nights, DateTimeOffset now, CancellationToken ct)
    {
        // Only the worker that has claimed the house writes these.
        var link = await db.Channels.Where(c => c.HouseId == house).Select(c => new
        {
            Calls = nights ? c.NightCalls : c.PriceCalls,
            Until = nights ? c.NightsBlockedUntil : c.PricesBlockedUntil,
        }).FirstAsync(ct);
        if (link.Until > now)
        {
            return link.Until;
        }
        List<DateTimeOffset> calls = [.. link.Calls.Where(c => now - c < TimeSpan.FromMinutes(1))];
        if (calls.Count >= PerMinute)
        {
            return calls[0].AddMinutes(1);
        }
        calls.Add(now);
        IQueryable<ChannelLink> row = db.Channels.Where(c => c.HouseId == house);
        await (nights
            ? row.ExecuteUpdateAsync(u => u.SetProperty(c => c.NightCalls, calls), ct)
            : row.ExecuteUpdateAsync(u => u.SetProperty(c => c.PriceCalls, calls), ct));
        return null;
    }

    private Task<int> ClearErrorAsync(Guid houseId, CancellationToken ct) =>
        db.Channels.Where(c => c.HouseId == houseId && c.SendError != null && c.Attempts == 0
                               && !db.ChannelChanges.Any(x => x.HouseId == houseId && x.Attempts > 0))
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.SendError, (string?)null), ct);

    /// <param name="opening">Gets the rows with a free night, when none may open now.</param>
    private async Task<JsonArray> NightsAsync(
        ChannelLink link, List<ChannelChange> rows, DateTimeOffset now, bool mayOpen, List<long> opening, CancellationToken ct)
    {
        List<DateOnly> days = Days(rows, link.House!, now);
        if (days.Count == 0)
        {
            return [];
        }
        // Read again: the owner may have closed it, or begun to link an account, since the link was read.
        bool open = await db.Channels.AnyAsync(c => c.HouseId == link.HouseId && c.State == ChannelLinkState.Open && !c.NightsHeld, ct);
        DateOnly from = days[0], end = days[^1].AddDays(1);
        List<(DateOnly From, DateOnly To)> taken = [];
        if (open)
        {
            taken.AddRange((await db.Bookings.AsNoTracking()
                    .Where(b => b.HouseId == link.HouseId && b.Status != BookingStatus.Cancelled && b.CheckIn < end && b.CheckOut > from)
                    .Select(b => new { b.CheckIn, b.CheckOut }).ToListAsync(ct))
                .Select(b => (b.CheckIn, b.CheckOut)));
            taken.AddRange((await db.Tenancies.AsNoTracking()
                    .Where(t => t.HouseId == link.HouseId && t.StartsOn < end && (t.EndsOn == null || t.EndsOn > from))
                    .Select(t => new { t.StartsOn, t.EndsOn }).ToListAsync(ct))
                .Select(t => (t.StartsOn, t.EndsOn ?? DateOnly.MaxValue)));
        }
        bool Free(DateOnly d) => open && !taken.Any(t => t.From <= d && d < t.To);
        if (!mayOpen)
        {
            opening.AddRange(rows.Where(r => days.Exists(d => r.From <= d && d < r.To && Free(d))).Select(r => r.Id));
            days.RemoveAll(Free);
        }
        return Ranges(days, d => Free(d) ? 1 : 0, free => new JsonObject
        {
            ["property_id"] = link.PropertyId,
            ["room_type_id"] = link.RoomTypeId,
            ["availability"] = free,
        });
    }

    private async Task<JsonArray> PricesAsync(ChannelLink link, List<ChannelChange> rows, DateTimeOffset now, CancellationToken ct)
    {
        List<DateOnly> days = Days(rows, link.House!, now);
        if (days.Count == 0)
        {
            return [];
        }
        DateOnly from = days[0], last = days[^1];
        House h = await db.Houses.AsNoTracking().FirstAsync(x => x.Id == link.HouseId, ct);
        Dictionary<DateOnly, NightPrice> own = await db.Prices.AsNoTracking()
            .Where(p => p.HouseId == h.Id && p.Night >= from && p.Night <= last).ToDictionaryAsync(p => p.Night, ct);
        return Ranges(days, d =>
        {
            NightPrice? p = own.GetValueOrDefault(d);
            return (Price: p?.Price ?? h.NightlyRate ?? 0m, MinNights: p?.MinNights ?? h.MinNights ?? 1);
        }, n =>
        {
            var v = new JsonObject
            {
                ["property_id"] = link.PropertyId,
                ["rate_plan_id"] = link.RatePlanId,
                ["min_stay_arrival"] = n.MinNights,
                // A night without a price is not for sale. Channex takes no rate of 0.
                ["stop_sell"] = n.Price <= 0m,
            };
            if (n.Price > 0m)
            {
                v["rate"] = n.Price.ToString("0.00", CultureInfo.InvariantCulture);
            }
            return v;
        });
    }

    /// <summary>The changed nights that Channex keeps, in order and each once.</summary>
    private static List<DateOnly> Days(List<ChannelChange> rows, House h, DateTimeOffset now)
    {
        DateOnly today = ChannelHouse.Today(h, now);
        return [.. Enumerable.Range(0, ChannelHouse.Days).Select(today.AddDays).Where(d => rows.Any(r => r.From <= d && d < r.To))];
    }

    /// <summary>One value for each run of nights that follow each other and are the same.</summary>
    private static JsonArray Ranges<T>(List<DateOnly> days, Func<DateOnly, T> of, Func<T, JsonObject> write)
    {
        var all = new JsonArray();
        for (int i = 0; i < days.Count;)
        {
            T value = of(days[i]);
            int last = i;
            while (last + 1 < days.Count && days[last + 1] == days[last].AddDays(1) && EqualityComparer<T>.Default.Equals(of(days[last + 1]), value))
            {
                last++;
            }
            JsonObject v = write(value);
            v["date_from"] = days[i].ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            v["date_to"] = days[last].ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            all.Add(v);
            i = last + 1;
        }
        return all;
    }

    private static TimeSpan Wait(int attempts, ChannexException e)
    {
        TimeSpan wait = FirstWait * Math.Pow(2, Math.Min(attempts, 10));
        wait = wait < LongestWait ? wait : LongestWait;
        return e.RetryAfter is { } asked ? asked > wait || e.Status == System.Net.HttpStatusCode.TooManyRequests ? asked : wait : wait;
    }

    private static string Short(string s) => s.Length <= 500 ? s : s[..500];

    // Channex's certification asks for the task ids.
    [LoggerMessage(1, LogLevel.Information, "Channex {Endpoint} of house {House}: {Ranges} ranges sent, tasks {Tasks}.")]
    private static partial void LogSent(ILogger log, string endpoint, Guid house, int ranges, string tasks);

    [LoggerMessage(2, LogLevel.Warning, "Channex {What} of house {House} not sent. Next try at {Retry}.")]
    private static partial void LogFailed(ILogger log, Exception e, string what, Guid house, DateTimeOffset retry);
}
