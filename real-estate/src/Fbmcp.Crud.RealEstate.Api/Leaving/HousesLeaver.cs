// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

/// <summary>
/// Removes everything of a person who deletes their account. Their houses are closed on the booking platforms first, and
/// nothing is deleted before the platforms know: otherwise a guest could still book a house that nobody looks after.
/// Houses that others own too stay with them. Then the database removes the rows, and what is left at Channex follows.
/// </summary>
internal sealed class HousesLeaver(RealEstateDbContext db, ChannexClient channex, ChannelWake wake) : IForgetsPeople
{
    public async Task<string?> ForgetAsync(string userId, CancellationToken ct)
    {
        // With what they own alone by now, after the others who owned it went.
        IQueryable<string> together = db.OwnersWith(new Caller(userId));
        IQueryable<string> last = together.Except(db.CoOwners.OwnedByAny(together).Where(c => c.UserId != userId).Select(c => c.OwnerId));
        IQueryable<Guid> theirs = db.Houses.OwnedBy(userId, last).Select(h => h.Id);
        foreach (Guid house in await db.Channels.Where(c => theirs.Contains(c.HouseId) && c.State == ChannelLinkState.Open).Select(c => c.HouseId).ToListAsync(ct))
        {
            await using IDbContextTransaction tx = await db.LockCalendar(house, ct);
            await db.StopSellingAsync(house, ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }
        await DropWhatCannotBeSentAsync(theirs, ct);
        // False while a platform still has to hear that nights are closed.
        bool gone = await db.Database.SqlQuery<bool>($"SELECT forget_person({userId}) AS \"Value\"").SingleAsync(ct);
        wake.Now();
        return !gone ? "the booking platforms, which still have to close the houses"
            : await db.ChannelLeftovers.OwnedBy(userId, db.EndedOwners.Where(e => e.UserId == userId).Select(e => e.OwnerId)).AnyAsync(ct) ? "the connection to the booking platforms, which is being removed there"
            : null;
    }

    public async Task<IReadOnlyList<string>> EndedAsync(string userId, CancellationToken ct) =>
        await db.EndedOwners.Where(e => e.UserId == userId).Select(e => e.OwnerId).ToListAsync(ct);

    /// <summary>
    /// A property that Channex does not have any more cannot be sold, and nothing can be sent to it. That happens after the
    /// database was brought back from a backup in which the house still was.
    /// </summary>
    private async Task DropWhatCannotBeSentAsync(IQueryable<Guid> theirs, CancellationToken ct)
    {
        var failing = await db.Channels.Where(c => theirs.Contains(c.HouseId) && c.PropertyId != null && db.ChannelChanges.Any(x => x.HouseId == c.HouseId && x.Attempts > 0))
            .Select(c => new { c.HouseId, c.PropertyId }).ToListAsync(ct);
        foreach (var c in failing)
        {
            try
            {
                if (!await channex.HasPropertyAsync(c.PropertyId!, ct))
                {
                    await db.ChannelChanges.Where(x => x.HouseId == c.HouseId).ExecuteDeleteAsync(ct);
                }
            }
            catch (ChannexException)
            {
                // Not known now. It is asked again at the next round.
                return;
            }
        }
    }
}
