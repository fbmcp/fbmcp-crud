// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// What must be sent to the platforms. Every save that moves a night or a price calls this in its own transaction,
/// holding the house's calendar, so no change is lost. A house that is not open on the platforms queues nothing.
/// </summary>
internal static class ChannelQueue
{
    /// <summary>Before and after every night that can be sent.</summary>
    private static readonly DateOnly Start = new(2000, 1, 1);
    private static readonly DateOnly End = new(9000, 1, 1);

    /// <summary>The nights from <paramref name="from"/> up to <paramref name="to"/> (not included; null: no end) may be free or taken now.</summary>
    public static Task QueueNights(this RealEstateDbContext db, Guid houseId, DateOnly from, DateOnly? to, CancellationToken ct) =>
        db.Queue(houseId, ChannelChangeKind.Nights, from, to ?? End, ct);

    public static Task QueuePrices(this RealEstateDbContext db, Guid houseId, DateOnly from, DateOnly to, CancellationToken ct) =>
        db.Queue(houseId, ChannelChangeKind.Prices, from, to, ct);

    /// <summary>Queues every night, without asking whether the house is open.</summary>
    /// <param name="routine">Nothing changed: it goes after everything else, and in one call instead of first what closes and then what opens.</param>
    public static void QueueAll(this RealEstateDbContext db, Guid houseId, ChannelChangeKind kind, bool routine = false) =>
        db.ChannelChanges.Add(new ChannelChange { HouseId = houseId, Kind = kind, From = Start, To = End, Routine = routine, NeedsReading = routine && kind == ChannelChangeKind.Nights });

    /// <summary>
    /// Takes an open house off the platforms: every night is closed there. The link stays until they know. It needs the
    /// house's calendar, and saves.
    /// </summary>
    public static async Task StopSellingAsync(this RealEstateDbContext db, Guid houseId, CancellationToken ct)
    {
        if (await db.Channels.FirstOrDefaultAsync(c => c.HouseId == houseId, ct) is not { State: ChannelLinkState.Open } link)
        {
            return;
        }
        await db.ChannelChanges.Where(c => c.HouseId == houseId).ExecuteDeleteAsync(ct);
        link.State = ChannelLinkState.Closed;
        link.LiveAt = null;
        (link.DetailsChanged, link.Attempts, link.RetryAt, link.SendError) = (false, 0, null, null);
        if (link.RatePlanId is not null)
        {
            db.QueueAll(houseId, ChannelChangeKind.Nights);
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task Queue(
        this RealEstateDbContext db, Guid houseId, ChannelChangeKind kind, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to > from && await db.Channels.AnyAsync(c => c.HouseId == houseId && c.State == ChannelLinkState.Open, ct))
        {
            db.ChannelChanges.Add(new ChannelChange { HouseId = houseId, Kind = kind, From = from, To = to });
        }
    }
}
