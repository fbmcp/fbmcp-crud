// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>What only Channex knows (the linked accounts and the guests' requests), and the daily repeat of everything.</summary>
internal sealed partial class ChannelUpkeep(
    RealEstateDbContext db, ChannelAccounts accounts, ChannelRequests requests, TimeProvider time, ILogger<ChannelUpkeep> log)
{
    private const long AccountsKey = 0x4348_414E_4E45_59;
    private const long RequestsKey = 0x4348_414E_4E45_5A;
    private const long DailyKey = 0x4348_414E_4E45_5B;

    /// <summary>How many houses are put in the queue at a time.</summary>
    private const int Batch = 500;

    public Task AccountsAsync(CancellationToken ct) => AskAsync(AccountsKey, accounts.ReadAsync, ct);

    public Task RequestsAsync(CancellationToken ct) => AskAsync(RequestsKey, requests.ReadAsync, ct);

    private async Task AskAsync(long key, Func<CancellationToken, Task> read, CancellationToken ct)
    {
        if (!await db.Channels.AnyAsync(ct))
        {
            return;
        }
        try
        {
            await ChannelLock.RunAsync(db, key, () => read(ct), ct);
        }
        catch (ChannexException e)
        {
            // Bookings are read and nights are sent without it.
            LogNotAsked(log, e);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Once a day everything of a house is sent: it adds the new last day and repairs whatever was changed at Channex.
    /// Each house has its own time, so the work is spread over the day.
    /// </summary>
    public Task DailyAsync(CancellationToken ct) => ChannelLock.RunAsync(db, DailyKey, async () =>
    {
        DateTimeOffset now = time.GetUtcNow(), tomorrow = now.AddDays(1);
        List<ChannelLink> due = await db.Channels.Where(c => c.State == ChannelLinkState.Open && (c.NextFullAt == null || c.NextFullAt <= now))
            .OrderBy(c => c.NextFullAt).Take(Batch).ToListAsync(ct);
        List<Guid> ids = [.. due.Select(c => c.HouseId)];
        // Those of yesterday that still wait are sent with the values of today.
        HashSet<Guid> waiting = [.. await db.ChannelChanges.Where(c => c.Routine && ids.Contains(c.HouseId)).Select(c => c.HouseId).ToListAsync(ct)];
        foreach (ChannelLink link in due)
        {
            link.NextFullAt = link.NextFullAt?.AddDays(1) is { } next && next > now ? next : tomorrow;
            if (!waiting.Contains(link.HouseId))
            {
                db.QueueAll(link.HouseId, ChannelChangeKind.Nights, routine: true);
                db.QueueAll(link.HouseId, ChannelChangeKind.Prices, routine: true);
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }, ct);

    [LoggerMessage(1, LogLevel.Warning, "The linked accounts or the guests' requests could not be read. It is tried again.")]
    private static partial void LogNotAsked(ILogger log, Exception e);
}
