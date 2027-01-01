// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The people who own houses with the caller. New ones come only through <see cref="HouseSharing"/>.</summary>
internal sealed class CoOwnerService(RealEstateDbContext db, HouseAccess access, IServiceScopeFactory scopes)
{
    /// <summary>Each group of owners that the caller is one of, with the houses they own.</summary>
    public async Task<List<OwnershipDto>> ListAsync(Caller caller, CancellationToken ct)
    {
        ILookup<string, CoOwner> owners = (await Shared(caller).AsNoTracking().OrderBy(c => c.AddedAt).ThenBy(c => c.Id).ToListAsync(ct)).ToLookup(c => c.OwnerId, StringComparer.Ordinal);
        ILookup<string, Guid> houses = (await access.Houses(caller, HouseAction.ReadTeam).OrderBy(h => h.Name).ThenBy(h => h.Id).Select(h => new { h.Id, h.OwnerId }).ToListAsync(ct))
            .ToLookup(h => h.OwnerId, h => h.Id, StringComparer.Ordinal);
        // Without a house there is nothing that they share any more.
        return [.. owners.Where(g => houses.Contains(g.Key)).Select(g => new OwnershipDto(
            Guid.Parse(g.Key), g.Any(c => c.UserId == caller.Id && c.Manages), [.. houses[g.Key]],
            [.. g.Select(c => new CoOwnerDto(c.Id, c.Email.Text, c.UserId == caller.Id, c.Manages, c.AddedAt))]))];
    }

    /// <summary>
    /// Takes the houses from one of their owners, from that person's next request on. Whoever manages them may do it, and
    /// everyone for themselves. The others keep the houses and everything in them.
    /// </summary>
    public async Task<Outcome<Done>> RemoveAsync(Caller caller, Guid id, CancellationToken ct)
    {
        if (await Shared(caller).AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } one)
        {
            return Outcome.Missing;
        }
        bool self = one.UserId == caller.Id;
        if (!self && !await db.OwnersWith(caller, managing: true).ContainsAsync(one.OwnerId, ct))
        {
            return Outcome.Refused("Only the one who manages these houses can remove another owner.");
        }
        // The caller's account of the database cannot change who owns.
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        RealEstateDbContext all = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        await using var tx = await all.Database.BeginTransactionAsync(ct);
        await all.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({one.OwnerId}, 2))", ct);
        // As it is now, and not as it was before the lock.
        if (!self && !await all.OwnersWith(caller, managing: true).ContainsAsync(one.OwnerId, ct))
        {
            return Outcome.Missing;
        }
        if (await all.CoOwners.OwnedBy(one.OwnerId).CountAsync(ct) < 2)
        {
            return Outcome.Refused("You are the only owner of these houses. Invite someone first, or delete the houses.");
        }
        int gone = await all.CoOwners.OwnedBy(one.OwnerId).Where(c => c.Id == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return gone == 1 ? Outcome.Done : Outcome.Missing;
    }

    private IQueryable<CoOwner> Shared(Caller caller) => db.CoOwners.OwnedByAny(db.OwnersWith(caller));
}
