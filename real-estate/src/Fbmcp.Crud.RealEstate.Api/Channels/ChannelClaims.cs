// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// The waiting list: which house is sent for next, and that only one worker sends for it. Changed nights go first, then
/// changed prices, then what is only repeated once a day.
/// </summary>
internal sealed class ChannelClaims(RealEstateDbContext db, ChannelCalls calls, TimeProvider time)
{
    /// <summary>Longer than a worker may take for one house. After a crash the house is free again by itself.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    /// <summary>A worker gives up before its claim ends, so two never send for the same house.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(4);

    /// <summary>
    /// How long after a reading of the bookings a night may still open. It keeps the time short in which a guest can
    /// book a night there that opens again here.
    /// </summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    /// <summary>The next house, which is the caller's until <see cref="FreeAsync"/>. Null: nothing can be sent now.</summary>
    public async Task<Guid?> TakeAsync(CancellationToken ct)
    {
        if (await calls.PausedAsync(CallGroup.Other, ct))
        {
            return null;
        }
        DateTimeOffset now = time.GetUtcNow(), until = now + Longest;
        long upTo = await OpenUpToAsync(ct);
        // A house whose place at Channex is not made yet comes first: its owner is waiting for it.
        List<Guid> taken = await db.Database.SqlQuery<Guid>(
            $"""
             UPDATE channel_links SET claimed_until = {until} WHERE house_id = (
                 SELECT l.house_id FROM channel_links l
                 WHERE l.state = 'Open' AND (l.rate_plan_id IS NULL OR l.details_changed)
                   AND (l.retry_at IS NULL OR l.retry_at <= {now}) AND (l.claimed_until IS NULL OR l.claimed_until <= {now})
                 ORDER BY l.created_at LIMIT 1 FOR UPDATE SKIP LOCKED)
             RETURNING house_id AS "Value"
             """).ToListAsync(ct);
        if (taken.Count == 0)
        {
            taken = await db.Database.SqlQuery<Guid>(
                $"""
                 UPDATE channel_links SET claimed_until = {until} WHERE house_id = (
                     SELECT l.house_id FROM channel_changes c JOIN channel_links l ON l.house_id = c.house_id
                     WHERE l.rate_plan_id IS NOT NULL
                       AND (c.retry_at IS NULL OR c.retry_at <= {now}) AND (l.claimed_until IS NULL OR l.claimed_until <= {now})
                       AND (NOT c.needs_reading OR (c.id <= {upTo} AND l.receive_error IS NULL))
                     ORDER BY c.routine, c.kind, c.id LIMIT 1 FOR UPDATE OF l SKIP LOCKED)
                 RETURNING house_id AS "Value"
                 """).ToListAsync(ct);
        }
        return taken.Count == 0 ? null : taken[0];
    }

    public Task FreeAsync(Guid house) =>
        db.Channels.Where(c => c.HouseId == house).ExecuteUpdateAsync(u => u.SetProperty(c => c.ClaimedUntil, (DateTimeOffset?)null), CancellationToken.None);

    /// <summary>The last change whose nights may open now: the bookings were read, to the end, after it was made and just now. 0: none.</summary>
    public async Task<long> OpenUpToAsync(CancellationToken ct)
    {
        DateTimeOffset oldest = time.GetUtcNow() - Fresh;
        return await db.ChannelProgress.Where(p => p.ReadAt >= oldest && p.ReadRetryAt == null).Select(p => p.ReadUpTo).FirstOrDefaultAsync(ct);
    }

    /// <summary>Whether nights wait only for the bookings to be read again.</summary>
    public Task<bool> OpeningsWaitAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        return db.ChannelChanges.AnyAsync(c => c.NeedsReading && (c.RetryAt == null || c.RetryAt <= now)
            && db.Channels.Any(l => l.HouseId == c.HouseId && l.ReceiveError == null), ct);
    }
}
