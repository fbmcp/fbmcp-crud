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
/// again, later each time, until it works.
/// </summary>
internal sealed partial class ChannelSender(
    RealEstateDbContext db, ChannexClient channex, ChannelThrottle throttle, TimeProvider time, ILogger<ChannelSender> log)
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    /// <summary>How long nights that may not open yet wait before they are looked at again.</summary>
    private static readonly TimeSpan HeldWait = TimeSpan.FromMinutes(1);

    /// <summary>Returns whether nights were sent.</summary>
    /// <param name="held">A booking of the house could not be read: taken nights are closed, but none may open.</param>
    /// <exception cref="ChannexException">Channex is down: the other houses need not be tried now.</exception>
    public async Task<bool> SendAsync(Guid houseId, bool held, CancellationToken ct)
    {
        if (held && !await db.Channels.AnyAsync(c => c.HouseId == houseId && c.LiveAt != null, ct))
        {
            DateTimeOffset later = time.GetUtcNow() + HeldWait;
            await db.Channels.Where(c => c.HouseId == houseId).ExecuteUpdateAsync(u => u.SetProperty(c => c.RetryAt, later), ct);
            await db.ChannelChanges.Where(c => c.HouseId == houseId).ExecuteUpdateAsync(u => u.SetProperty(c => c.RetryAt, later), ct);
            return false;
        }
        if (await PrepareAsync(houseId, ct) is not { } link)
        {
            return false;
        }
        if (link.LiveAt is null && link.State == ChannelLinkState.Open)
        {
            // Nothing is for sale before its price is known there.
            return await SendAsync(link, ChannelChangeKind.Prices, held, ct) != Outcome.Waiting
                && await SendAsync(link, ChannelChangeKind.Nights, held, ct) == Outcome.Sent;
        }
        // Taken nights go first, and a price that is refused does not hold them back.
        Outcome nights = await SendAsync(link, ChannelChangeKind.Nights, held, ct);
        await SendAsync(link, ChannelChangeKind.Prices, held, ct);
        return nights == Outcome.Sent;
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
        catch (ChannexException e)
        {
            DateTimeOffset retry = time.GetUtcNow() + Wait(link.Attempts, e);
            await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.Attempts, c => c.Attempts + 1)
                .SetProperty(c => c.RetryAt, retry).SetProperty(c => c.SendError, Short(e.Message)), CancellationToken.None);
            LogFailed(log, e, "details", houseId, retry);
            if (e.Down)
            {
                throw;
            }
            return ready ? link : null;
        }
    }

    private enum Outcome { Nothing, Sent, Waiting }

    private async Task<Outcome> SendAsync(ChannelLink link, ChannelChangeKind kind, bool held, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        IQueryable<ChannelChange> queue = db.ChannelChanges.Where(c => c.HouseId == link.HouseId && c.Kind == kind);
        if (!await queue.AnyAsync(ct))
        {
            return Outcome.Nothing;
        }
        if (!await queue.AnyAsync(c => c.RetryAt == null || c.RetryAt <= now, ct))
        {
            return Outcome.Waiting;
        }
        if (throttle.Take(link.HouseId, kind) is { } free)
        {
            await queue.ExecuteUpdateAsync(u => u.SetProperty(c => c.RetryAt, free), ct);
            return Outcome.Waiting;
        }
        // The nights that would open stay in the queue until every booking of the house is read.
        bool closeOnly = held && kind == ChannelChangeKind.Nights;

        List<ChannelChange> rows;
        JsonArray values;
        await using (IDbContextTransaction tx = await db.LockCalendar(link.HouseId, ct))
        {
            // The lock makes sure that a change in the queue can also be read. It is let go before the call.
            rows = await queue.AsNoTracking().ToListAsync(ct);
            values = kind == ChannelChangeKind.Nights ? await NightsAsync(link, rows, now, closeOnly, ct) : await PricesAsync(link, rows, now, ct);
            await tx.CommitAsync(ct);
        }
        List<long> ids = [.. rows.Select(r => r.Id)];
        try
        {
            if (values.Count > 0)
            {
                string endpoint = kind == ChannelChangeKind.Nights ? "availability" : "restrictions";
                int ranges = values.Count;
                IReadOnlyList<string> tasks = await channex.PushAsync(endpoint, values, ct);
                LogSent(log, endpoint, link.HouseId, ranges, string.Join(", ", tasks));
            }
        }
        catch (ChannexException e)
        {
            TimeSpan wait = Wait(rows.Max(r => r.Attempts), e);
            DateTimeOffset retry = now + wait;
            if (e.RetryAfter is not null)
            {
                throttle.Block(link.HouseId, kind, retry);
            }
            await db.ChannelChanges.Where(c => ids.Contains(c.Id)).ExecuteUpdateAsync(
                u => u.SetProperty(c => c.Attempts, c => c.Attempts + 1).SetProperty(c => c.RetryAt, retry), CancellationToken.None);
            await db.Channels.Where(c => c.HouseId == link.HouseId)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.SendError, Short(e.Message)), CancellationToken.None);
            LogFailed(log, e, kind.ToString(), link.HouseId, retry);
            if (e.Down)
            {
                throw;
            }
            return Outcome.Waiting;
        }
        // Only what was read above: a change made during the call has its own row and is sent next.
        IQueryable<ChannelChange> read = db.ChannelChanges.Where(c => ids.Contains(c.Id));
        if (closeOnly)
        {
            DateTimeOffset later = now + HeldWait;
            await read.ExecuteUpdateAsync(u => u.SetProperty(c => c.Attempts, 0).SetProperty(c => c.RetryAt, later), CancellationToken.None);
        }
        else
        {
            await read.ExecuteDeleteAsync(CancellationToken.None);
        }
        DateTimeOffset sent = time.GetUtcNow();
        await db.Channels.Where(c => c.HouseId == link.HouseId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.LastSentAt, sent), CancellationToken.None);
        if (kind == ChannelChangeKind.Nights)
        {
            await db.Channels.Where(c => c.HouseId == link.HouseId && c.State == ChannelLinkState.Open && c.LiveAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.LiveAt, sent), CancellationToken.None);
        }
        await ClearErrorAsync(link.HouseId, ct);
        return Outcome.Sent;
    }

    private Task<int> ClearErrorAsync(Guid houseId, CancellationToken ct) =>
        db.Channels.Where(c => c.HouseId == houseId && c.SendError != null && c.Attempts == 0
                               && !db.ChannelChanges.Any(x => x.HouseId == houseId && x.Attempts > 0))
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.SendError, (string?)null), ct);

    private async Task<JsonArray> NightsAsync(ChannelLink link, List<ChannelChange> rows, DateTimeOffset now, bool closeOnly, CancellationToken ct)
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
        if (closeOnly)
        {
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

/// <summary>
/// The wait after Channex's bookings could not be read. Nothing is sent without them, so every call would be in vain.
/// </summary>
internal sealed class ChannelPause(TimeProvider time)
{
    private static readonly TimeSpan First = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private DateTimeOffset _until;
    private int _failures;

    public bool Active
    {
        get
        {
            lock (_lock)
            {
                return time.GetUtcNow() < _until;
            }
        }
    }

    public void Failed(TimeSpan? asked)
    {
        lock (_lock)
        {
            TimeSpan wait = First * Math.Pow(2, Math.Min(_failures++, 10));
            wait = wait < Longest ? wait : Longest;
            _until = time.GetUtcNow() + (asked > wait ? asked.Value : wait);
        }
    }

    public void Worked()
    {
        lock (_lock)
        {
            _failures = 0;
        }
    }
}

/// <summary>Channex takes 10 calls a minute for each property and kind. A call too many waits here instead of being refused there.</summary>
internal sealed class ChannelThrottle(TimeProvider time)
{
    public const int PerMinute = 10;

    private readonly Dictionary<(Guid, ChannelChangeKind), Queue<DateTimeOffset>> _calls = [];
    private readonly Dictionary<(Guid, ChannelChangeKind), DateTimeOffset> _blocked = [];
    private readonly Lock _lock = new();

    /// <summary>Takes a call. Null: it may go out now; otherwise, when to ask again.</summary>
    public DateTimeOffset? Take(Guid house, ChannelChangeKind kind)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_lock)
        {
            if (_blocked.TryGetValue((house, kind), out DateTimeOffset until))
            {
                if (now < until)
                {
                    return until;
                }
                _blocked.Remove((house, kind));
            }
            if (!_calls.TryGetValue((house, kind), out Queue<DateTimeOffset>? calls))
            {
                _calls[(house, kind)] = calls = new Queue<DateTimeOffset>();
            }
            DateTimeOffset first;
            while (calls.TryPeek(out first) && now - first >= TimeSpan.FromMinutes(1))
            {
                calls.Dequeue();
            }
            if (calls.Count >= PerMinute)
            {
                return first.AddMinutes(1);
            }
            calls.Enqueue(now);
            return null;
        }
    }

    public void Block(Guid house, ChannelChangeKind kind, DateTimeOffset until)
    {
        lock (_lock)
        {
            _blocked[(house, kind)] = until;
        }
    }
}
