// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// Gives houses to people who own them together. Such houses belong to an id of their own, for which everything about them is
/// encrypted anew. The houses move with the rights of the owner who sent the invitation and not with more, so the database
/// itself refuses a house that is not theirs. Each step can be done again: when something breaks off, accepting once more finishes it.
/// </summary>
internal sealed class HouseSharing(IServiceScopeFactory scopes, IOwnAccount account, ChannelWake wake, TimeProvider time)
{
    /// <summary>The most people who may own a house together.</summary>
    public const int MaxOwners = 20;

    /// <summary>What belongs to a house and is encrypted. The rest of it follows its house by itself.</summary>
    private static readonly Dictionary<Type, string> Texts = new()
    {
        [typeof(House)] = "id = ANY (@id)",
        [typeof(Booking)] = "house_id = ANY (@id)",
        [typeof(Tenancy)] = "house_id = ANY (@id)",
        [typeof(MaintenanceTask)] = "house_id = ANY (@id)",
        [typeof(TaskNote)] = "house_id = ANY (@id)",
        [typeof(LedgerEntry)] = "house_id = ANY (@id)",
        [typeof(HouseFact)] = "house_id = ANY (@id)",
        [typeof(HouseCode)] = "house_id = ANY (@id)",
        [typeof(Review)] = "house_id = ANY (@id)",
        [typeof(ReviewMention)] = "review_id IN (SELECT r.id FROM public.reviews r WHERE r.house_id = ANY (@id))",
    };

    /// <summary>What belongs to a house and is encrypted, but does not go with it: see <see cref="MoveAsync"/>.</summary>
    internal static readonly Type[] NotMoved = [typeof(ChannelRequest), typeof(PersonMark), typeof(TeamPerson), typeof(Invitation), typeof(CoOwner)];

    internal static IEnumerable<Type> Moved => Texts.Keys;

    /// <summary>Makes the caller an owner of the houses of an invitation that was sent to them.</summary>
    /// <param name="i">Found by its secret, and for the caller's own address.</param>
    public async Task<Outcome<AcceptedDto>> AcceptAsync(Caller caller, Invitation i, CancellationToken ct)
    {
        var inviter = new Caller(i.InvitedBy);
        Guid[] houses;
        string source;
        bool all;
        await using (AsyncServiceScope scope = ScopeOf(inviter))
        {
            RealEstateDbContext db = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
            List<Guid> asked = [.. i.Houses.Select(h => h.HouseId)];
            // Whoever invited may manage none of them any more.
            var found = await scope.ServiceProvider.GetRequiredService<HouseAccess>().Houses(inviter, HouseAction.ShareHouse).Where(h => asked.Contains(h.Id))
                .OrderBy(h => h.Id).Select(h => new { h.Id, h.OwnerId }).ToListAsync(ct);
            if (found.Count == 0 || found.Select(h => h.OwnerId).Distinct(StringComparer.Ordinal).Count() != 1)
            {
                return Outcome.Missing;
            }
            houses = [.. found.Select(h => h.Id)];
            source = found[0].OwnerId;
            all = source != inviter.Id && await db.Houses.OwnedBy(source).CountAsync(ct) == houses.Length;
            if (!all && await StillSoldAsync(db, houses, ct))
            {
                return Outcome.Refused("The booking platforms can still sell a house of this invitation. Its owner has to take it off them first, and can connect it again afterwards.");
            }
        }
        // Before anything of an owner is theirs, as for a first house.
        await account.BecomeOwnerAsync(ct);
        (string target, bool inside) = all ? (source, false) : await TargetAsync(caller, inviter, i, source, houses, ct);
        if (!all && !await MoveAsync(inviter, caller, source, target, houses, ct))
        {
            return Outcome.Refused("The houses changed just now. Try again.");
        }
        return await JoinAsync(caller, i, target, inside, ct);
    }

    private static Task<bool> StillSoldAsync(RealEstateDbContext db, Guid[] houses, CancellationToken ct) =>
        db.Channels.AnyAsync(c => houses.Contains(c.HouseId) && (c.State == ChannelLinkState.Open || db.ChannelChanges.Any(x => x.HouseId == c.HouseId)), ct);

    private AsyncServiceScope ScopeOf(Caller user)
    {
        AsyncServiceScope scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<DatabaseSession>().ActAs(user.Id);
        return scope;
    }

    /// <summary>
    /// The id under which the present owners and the caller own together. Those who do so already, with the same one managing,
    /// keep it. A new one has the present owners only: the caller joins when the houses are there.
    /// </summary>
    private async Task<(string Target, bool Inside)> TargetAsync(Caller caller, Caller inviter, Invitation i, string source, Guid[] houses, CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        RealEstateDbContext db = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // Two that accept at the same moment do not make two.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({source}, 2))", ct);
        IQueryable<string> theirs = db.OwnersWith(inviter, managing: true);
        ILookup<string, CoOwner> together = (await db.CoOwners.AsNoTracking().OwnedByAny(theirs).ToListAsync(ct)).ToLookup(c => c.OwnerId, StringComparer.Ordinal);
        List<(string UserId, string Email)> now = source == inviter.Id ? [(inviter.Id, i.InviterEmail!.Text)] : [.. together[source].Select(c => (c.UserId, c.Email.Text))];
        HashSet<string> present = [.. now.Select(c => c.UserId)], later = [.. present, caller.Id];
        string? target = together.FirstOrDefault(g => g.Key != source && later.SetEquals(g.Select(c => c.UserId)))?.Key;
        bool inside = target is not null;
        foreach (string made in target is null ? together.Where(g => g.Key != source && present.SetEquals(g.Select(c => c.UserId))).Select(g => g.Key) : [])
        {
            // Left over from a time that broke off.
            target = await db.Houses.OwnedBy(made).AnyAsync(ct) ? target : made;
        }
        DateTimeOffset at = time.GetUtcNow();
        if (target is null)
        {
            target = Guid.NewGuid().ToString("D");
            // In the order in which they will take over from each other.
            db.CoOwners.AddRange(now.Select((c, n) => new CoOwner
            {
                Id = Guid.CreateVersion7(),
                OwnerId = target,
                UserId = c.UserId,
                Email = c.Email,
                Manages = c.UserId == inviter.Id,
                AddedAt = at.AddMicroseconds(n),
            }));
            await db.SaveChangesAsync(ct);
        }
        // Who helps at the houses goes on helping, so the new owners have to know them.
        List<TeamPerson> there = await db.TeamPeople.AsNoTracking().OwnedBy(target).ToListAsync(ct);
        List<TeamPerson> help = await db.TeamPeople.AsNoTracking().OwnedBy(source).Where(p => p.UserId != caller.Id && db.Members.Any(m => m.UserId == p.UserId && houses.Contains(m.HouseId))).ToListAsync(ct);
        db.TeamPeople.AddRange(help.Where(p => !there.Exists(t => t.UserId == p.UserId)).Select(p => new TeamPerson
        {
            Id = Guid.CreateVersion7(),
            OwnerId = target,
            UserId = p.UserId,
            Name = p.Name?.Text,
            Email = p.Email.Text,
            AddedAt = p.AddedAt,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (target, inside);
    }

    /// <summary>
    /// Gives the houses to their new owner, all or none. What a guest did at a house that stays is not seen by the new owners, so
    /// a guest of both is from then on two people.
    /// </summary>
    /// <returns>False: the houses are not as they were a moment ago.</returns>
    private async Task<bool> MoveAsync(Caller inviter, Caller caller, string source, string target, Guid[] houses, CancellationToken ct)
    {
        await using AsyncServiceScope scope = ScopeOf(inviter);
        RealEstateDbContext db = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM houses WHERE id = ANY ({houses}) ORDER BY id FOR NO KEY UPDATE", ct);
        foreach (string owner in new[] { source, target }.Order(StringComparer.Ordinal))
        {
            await db.LockPeople(owner, ct);
        }
        IQueryable<House> theirs = scope.ServiceProvider.GetRequiredService<HouseAccess>().Houses(inviter, HouseAction.ShareHouse).OwnedBy(source).Where(h => houses.Contains(h.Id));
        if (await theirs.CountAsync(ct) != houses.Length || await StillSoldAsync(db, houses, ct))
        {
            return false;
        }
        // Whoever owns a house does not help there.
        await db.Members.Where(m => m.UserId == caller.Id && houses.Contains(m.HouseId)).ExecuteDeleteAsync(ct);
        if (await db.Database.SqlQuery<int>($"SELECT give_houses({houses}, {target}) AS \"Value\"").SingleAsync(ct) != houses.Length)
        {
            return false;
        }
        await db.GiveTextsAsync(source, target, Texts, houses, ct);
        await PeopleAsync(db, target, houses, ct);
        await tx.CommitAsync(ct);
        wake.Now();
        return true;
    }

    /// <summary>Makes the guests and tenants of the houses people of the new owner.</summary>
    private async Task PeopleAsync(RealEstateDbContext db, string target, Guid[] houses, CancellationToken ct)
    {
        Guid[] before = await db.Bookings.Where(b => houses.Contains(b.HouseId)).Select(b => b.PersonId)
            .Union(db.Tenancies.Where(t => houses.Contains(t.HouseId)).Select(t => t.PersonId)).ToArrayAsync(ct);
        Guid[] after = [.. before.Select(_ => Guid.CreateVersion7())];
        DateTimeOffset now = time.GetUtcNow();
        await db.PersonMarks.Where(m => db.Bookings.Any(b => b.Id == m.BookingId && houses.Contains(b.HouseId)) || db.Tenancies.Any(t => t.Id == m.TenancyId && houses.Contains(t.HouseId)))
            .ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO people (id, owner_id, created_at) SELECT a, {target}, {now} FROM unnest({after}) a;
             UPDATE bookings b SET person_id = p.after FROM unnest({before}, {after}) AS p(before, after) WHERE b.person_id = p.before AND b.house_id = ANY ({houses});
             UPDATE tenancies t SET person_id = p.after FROM unnest({before}, {after}) AS p(before, after) WHERE t.person_id = p.before AND t.house_id = ANY ({houses});
             """, ct);
        List<IStay> stays = [.. await db.Bookings.AsNoTracking().Where(b => houses.Contains(b.HouseId)).ToListAsync(ct), .. await db.Tenancies.AsNoTracking().Where(t => houses.Contains(t.HouseId)).ToListAsync(ct)];
        Auth.Keys.OwnerKey key = await db.OwnerKeyAsync(target, ct);
        foreach (IStay stay in stays)
        {
            foreach (PersonMark m in PersonMarks.Of(stay, key))
            {
                (m.Id, m.OwnerId, m.PersonId) = (Guid.CreateVersion7(), target, stay.PersonId);
                (m.BookingId, m.TenancyId) = (stay is Booking ? stay.Id : null, stay is Tenancy ? stay.Id : null);
                db.PersonMarks.Add(m);
            }
        }
        await db.SaveChangesAsync(ct);
        await db.ForgetAsync(before, ct);
    }

    /// <summary>The last step: the caller is one of the owners, and the invitation is used up.</summary>
    private async Task<Outcome<AcceptedDto>> JoinAsync(Caller caller, Invitation i, string target, bool inside, CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        RealEstateDbContext db = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        DateTimeOffset now = time.GetUtcNow();
        if (await db.Invitations.Where(x => x.Id == i.Id && x.ClosedAt == null && x.ExpiresAt > now).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClosedAt, now), ct) != 1)
        {
            return inside ? new AcceptedDto(HouseRole.CoOwner) : Outcome.Missing;
        }
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({target}, 2))", ct);
        IQueryable<CoOwner> owners = db.CoOwners.OwnedBy(target);
        if (!await owners.AnyAsync(c => c.UserId == caller.Id, ct))
        {
            int count = await owners.CountAsync(ct);
            if (count is 0 or >= MaxOwners)
            {
                return Outcome.Refused($"At most {MaxOwners} people can own a house together.");
            }
            db.CoOwners.Add(new CoOwner { Id = Guid.CreateVersion7(), OwnerId = target, UserId = caller.Id, Email = i.Email.Text, AddedAt = now });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new AcceptedDto(HouseRole.CoOwner);
    }
}
