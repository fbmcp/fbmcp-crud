// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Removes at Channex what belonged to a house or an owner that is gone here: first the connections to the platforms, then
/// the properties with their bookings, guests and messages, then the owner's group. The database notes what there is to
/// remove when it deletes the house, so nothing is forgotten when Channex cannot be reached.
/// </summary>
internal sealed partial class ChannelLeftovers(RealEstateDbContext db, ChannexClient channex, TimeProvider time, ILogger<ChannelLeftovers> log)
{
    private const long Key = 0x4348_414E_4E45_5E;
    private static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(1), LongestWait = TimeSpan.FromHours(6);

    /// <returns>Whether another one may be waiting.</returns>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        bool more = false;
        await ChannelLock.RunAsync(db, Key, async () => more = await NextAsync(ct), ct);
        return more;
    }

    /// <summary>Those that nothing of the same owner has to go before.</summary>
    public static IQueryable<ChannelLeftover> Ready(RealEstateDbContext db)
    {
        IQueryable<ChannelLeftover> all = db.ChannelLeftovers, accounts = all.Where(l => l.Kind == LeftoverKind.Account);
        return accounts
            .Concat(all.Where(l => l.Kind == LeftoverKind.Property).WhoseOwnerHasNone(accounts))
            .Concat(all.Where(l => l.Kind == LeftoverKind.Group).WhoseOwnerHasNone(all.Where(l => l.Kind != LeftoverKind.Group)));
    }

    private async Task<bool> NextAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (await Ready(db).AsNoTracking().Where(l => l.RetryAt == null || l.RetryAt <= now)
                .OrderBy(l => l.RetryAt != null).ThenBy(l => l.RetryAt).ThenBy(l => l.ExternalId).FirstOrDefaultAsync(ct) is not { } l)
        {
            return false;
        }
        IQueryable<ChannelLeftover> row = db.ChannelLeftovers.Where(x => x.Kind == l.Kind && x.ExternalId == l.ExternalId);
        try
        {
            await (l.Kind switch
            {
                LeftoverKind.Account => channex.RemoveAccountAsync(l.ExternalId, ct),
                LeftoverKind.Property => channex.RemovePropertyAsync(l.ExternalId, ct),
                _ => channex.RemoveGroupAsync(l.ExternalId, ct),
            });
            await row.ExecuteDeleteAsync(ct);
            return true;
        }
        catch (ChannexException e) when (e.NotSent)
        {
            // The calls that matter more come first.
            DateTimeOffset soon = now + FirstWait;
            await row.ExecuteUpdateAsync(u => u.SetProperty(x => x.RetryAt, soon), ct);
            return false;
        }
        catch (ChannexException e)
        {
            TimeSpan wait = FirstWait * Math.Pow(2, Math.Min(l.Attempts, 10));
            wait = wait < LongestWait ? wait : LongestWait;
            DateTimeOffset retry = now + (e.RetryAfter > wait ? e.RetryAfter.Value : wait);
            await row.ExecuteUpdateAsync(u => u.SetProperty(x => x.Attempts, x => x.Attempts + 1).SetProperty(x => x.RetryAt, retry), ct);
            LogNotRemoved(log, e, l.Kind, l.ExternalId, retry);
            return !e.Down;
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "The {Kind} {Id} of someone who left could not be removed at Channex. Next try at {Retry}.")]
    private static partial void LogNotRemoved(ILogger log, Exception e, LeftoverKind kind, string id, DateTimeOffset retry);
}
