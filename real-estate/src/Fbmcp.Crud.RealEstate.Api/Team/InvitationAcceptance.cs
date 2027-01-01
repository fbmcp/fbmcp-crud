// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// Turns an invitation into the rights it is about. Whoever accepts has none yet and the invitation is the owner's, so this
/// runs with the worker's account. It is found by the hash of its secret and by nothing else.
/// </summary>
internal sealed class InvitationAcceptance(IServiceScopeFactory scopes, HouseSharing sharing, TimeProvider time)
{
    /// <param name="email">The address that the caller's account has proved to be theirs.</param>
    public async Task<Outcome<AcceptedDto>> AcceptAsync(Caller caller, byte[] tokenHash, string email, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        RealEstateDbContext db = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        Invitation? i = await db.Invitations.AsNoTracking().Include(x => x.Houses)
            .FirstOrDefaultAsync(x => x.TokenHash == tokenHash && x.ClosedAt == null && x.ExpiresAt > now, ct);
        if (i is null)
        {
            return Outcome.Missing;
        }
        // Whoever has the link may know this much: it names neither the address nor the owner.
        if (i.Email.Text != TeamQueries.Address(email))
        {
            return Outcome.Refused("This invitation was sent to another email address. Sign in with the account that has that address.");
        }
        if (i.IsOwnedBy(caller.Id) || await db.OwnersWith(caller).ContainsAsync(i.OwnerId, ct))
        {
            return Outcome.Refused("These are your own houses, so you can do everything there already.");
        }
        if (i.Role == HouseRole.CoOwner)
        {
            return await sharing.AcceptAsync(caller, i, ct);
        }
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // Once: of two that come at the same moment the second one finds it closed.
        if (await db.Invitations.Where(x => x.Id == i.Id && x.ClosedAt == null && x.ExpiresAt > now).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClosedAt, now), ct) != 1)
        {
            return Outcome.Missing;
        }
        // Two invitations of one owner, accepted at the same moment, are still about one person.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({i.OwnerId + "/" + caller.Id}, 0))", ct);
        TeamPerson? person = await db.TeamPeople.OwnedBy(i.OwnerId).FirstOrDefaultAsync(p => p.UserId == caller.Id, ct);
        if (person is null)
        {
            db.TeamPeople.Add(person = new TeamPerson { Id = Guid.CreateVersion7(), OwnerId = i.OwnerId, UserId = caller.Id, AddedAt = now });
        }
        person.Email = i.Email.Text;
        person.Name = i.Name?.Text ?? person.Name;
        // The person first: the database takes members only of people whom it knows.
        await db.SaveChangesAsync(ct);
        List<Guid> houses = [.. i.Houses.Select(h => h.HouseId)];
        List<HouseMember> there = await db.Members.Where(m => m.UserId == caller.Id && houses.Contains(m.HouseId)).ToListAsync(ct);
        foreach (Guid house in houses)
        {
            HouseMember? m = there.Find(x => x.HouseId == house);
            if (m is null)
            {
                db.Members.Add(m = new HouseMember { HouseId = house, UserId = caller.Id, AddedAt = now });
            }
            (m.Role, m.SeesContacts, m.SeesCodes) = (i.Role, i.SeesContacts, i.SeesCodes);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new AcceptedDto(i.Role);
    }
}
