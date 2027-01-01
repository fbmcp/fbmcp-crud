// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Decides when the bookings are read. They are read when Channex announces one, when the program starts, when nights
/// wait to open, after nights opened, and once a day in case an announcement was lost. One running copy reads at a time.
/// </summary>
internal sealed partial class ChannelReader(
    RealEstateDbContext db, ChannelReceiver receiver, ChannelClaims claims, TimeProvider time, ILogger<ChannelReader> log)
{
    private const long LockKey = 0x4348_414E_4E45_58;

    internal static readonly TimeSpan CatchUp = TimeSpan.FromDays(1);

    /// <summary>The least time between two readings that only serve nights that open.</summary>
    internal static readonly TimeSpan ForOpenings = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    public async Task RunAsync(CancellationToken ct)
    {
        if (await db.Channels.AnyAsync(ct))
        {
            await ChannelLock.RunAsync(db, LockKey, () => ReadAsync(ct), ct);
        }
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        ChannelProgress p = await db.ChannelProgress.AsNoTracking().FirstAsync(ct);
        if (p.ReadRetryAt > now)
        {
            return;
        }
        try
        {
            int announced = await db.Channels.CountAsync(c => c.BookingsAskedAt != null, ct);
            bool due = p.ReadAt is not { } last || now - last >= CatchUp || p.BookingsAskedAt <= now
                       // One reading of everything costs no more than one of each of these houses.
                       || (announced > 0 && announced >= p.ReadPages)
                       || (now - last >= ForOpenings && (p.OpenedAt >= last || await claims.OpeningsWaitAsync(ct)));
            if (due)
            {
                await ReadAllAsync(p, ct);
            }
            else
            {
                await ReadAnnouncedAsync(ct);
            }
            if (p.ReadFailures > 0)
            {
                await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReadFailures, 0).SetProperty(x => x.ReadRetryAt, (DateTimeOffset?)null), ct);
            }
        }
        catch (ChannexException e) when (e.NotSent)
        {
            // The calls are stopped for everyone. The next round looks whether they are again allowed.
        }
        catch (ChannexException e)
        {
            TimeSpan wait = FirstWait * Math.Pow(2, Math.Min(p.ReadFailures, 10));
            wait = wait < LongestWait ? wait : LongestWait;
            DateTimeOffset retry = time.GetUtcNow() + (e.RetryAfter > wait ? e.RetryAfter.Value : wait);
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReadFailures, x => x.ReadFailures + 1).SetProperty(x => x.ReadRetryAt, retry), ct);
            LogNotRead(log, e, retry);
        }
    }

    private async Task ReadAllAsync(ChannelProgress p, CancellationToken ct)
    {
        DateTimeOffset began = time.GetUtcNow();
        long upTo = await db.ChannelChanges.MaxAsync(c => (long?)c.Id, ct) ?? 0;
        int pages = await receiver.DrainAsync(null, () => ReadAnnouncedAsync(ct), ct);
        DateTimeOffset read = time.GetUtcNow();
        // What was announced during the reading may be on a page that was read before it, so that stays.
        await db.Channels.Where(c => c.BookingsAskedAt < began).ExecuteUpdateAsync(u => u.SetProperty(c => c.BookingsAskedAt, (DateTimeOffset?)null), ct);
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReadAt, read).SetProperty(x => x.ReadUpTo, upTo).SetProperty(x => x.ReadPages, pages)
            .SetProperty(x => x.BookingsAskedAt, x => x.BookingsAskedAt == p.BookingsAskedAt ? null : x.BookingsAskedAt), ct);
    }

    private async Task ReadAnnouncedAsync(CancellationToken ct)
    {
        foreach (ChannelLink link in await db.Channels.AsNoTracking().Where(c => c.BookingsAskedAt != null && c.PropertyId != null).OrderBy(c => c.BookingsAskedAt).ToListAsync(ct))
        {
            await receiver.DrainAsync(link.PropertyId, null, ct);
            await db.Channels.Where(c => c.HouseId == link.HouseId && c.BookingsAskedAt == link.BookingsAskedAt)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.BookingsAskedAt, (DateTimeOffset?)null), ct);
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "The bookings at Channex could not be read. Next try at {Retry}.")]
    private static partial void LogNotRead(ILogger log, Exception e, DateTimeOffset retry);
}
