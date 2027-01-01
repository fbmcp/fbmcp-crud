// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net.Mail;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The people who help an owner: who they are, and what each may do at which house. New ones come only through
/// <see cref="InvitationService"/>.
/// </summary>
internal sealed class TeamService(RealEstateDbContext db, HouseAccess access, CoOwnerService owners, TimeProvider time)
{
    public async Task<TeamDto> GetAsync(Caller caller, CancellationToken ct)
    {
        List<TeamPerson> people = await People(caller).AsNoTracking().OrderBy(p => p.AddedAt).ThenBy(p => p.Id).ToListAsync(ct);
        IQueryable<House> houses = access.Houses(caller, HouseAction.ReadTeam);
        ILookup<(string Owner, string User), HouseMember> of = (await (from m in db.Members.AsNoTracking() join h in houses on m.HouseId equals h.Id select new { Member = m, h.OwnerId }).ToListAsync(ct))
            .ToLookup(m => (m.OwnerId, m.Member.UserId), m => m.Member);
        DateTimeOffset now = time.GetUtcNow();
        List<Invitation> open = await db.Invitations.AsNoTracking().OwnedBy(caller.Id, db.OwnersWith(caller)).Include(i => i.Houses)
            .Where(i => i.ClosedAt == null && i.ExpiresAt > now).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).ToListAsync(ct);
        return new TeamDto([.. people.Select(p => Dto(p, caller, of[(p.OwnerId, p.UserId)]))], [.. open.Select(i => i.Dto(caller))], await owners.ListAsync(caller, ct));
    }

    public async Task<Outcome<TeamPersonDto>> UpdateAsync(Caller caller, Guid id, TeamPersonInput body, CancellationToken ct)
    {
        var checks = new Checks();
        checks.MaxLength("name", body.Name, 100).That(body.Houses is not null, "houses", "Required.");
        foreach (MemberHouse h in body.Houses ?? [])
        {
            checks.Defined("houses", h.Role).That(h.Role != HouseRole.CoOwner, "houses", "Nobody is made an owner without an invitation.")
                .That(h.Role == HouseRole.Coordinator || !h.SeesContacts, "houses", "Only a coordinator can see contacts.");
        }
        checks.That(body.Houses is null || body.Houses.Select(h => h.HouseId).Distinct().Count() == body.Houses.Count, "houses", "Name each house once.");
        if (!checks.Ok)
        {
            return checks;
        }
        TeamPerson? p = await People(caller).FirstOrDefaultAsync(x => x.Id == id, ct);
        List<Guid> wanted = [.. body.Houses!.Select(h => h.HouseId)];
        if (p is null || await access.Houses(caller, HouseAction.ChangeTeam).OwnedBy(p.OwnerId).CountAsync(h => wanted.Contains(h.Id), ct) != wanted.Count)
        {
            return Outcome.Missing;
        }
        p.Name = string.IsNullOrWhiteSpace(body.Name) ? null : body.Name.Trim();
        List<Guid> own = await access.Houses(caller, HouseAction.ChangeTeam).OwnedBy(p.OwnerId).Select(h => h.Id).ToListAsync(ct);
        List<HouseMember> now = await db.Members.Where(m => m.UserId == p.UserId && own.Contains(m.HouseId)).ToListAsync(ct);
        db.Members.RemoveRange(now.Where(m => !wanted.Contains(m.HouseId)));
        foreach (MemberHouse h in body.Houses!)
        {
            HouseMember? m = now.Find(x => x.HouseId == h.HouseId);
            if (m is null)
            {
                db.Members.Add(m = new HouseMember { HouseId = h.HouseId, UserId = p.UserId, AddedAt = time.GetUtcNow() });
            }
            (m.Role, m.SeesContacts, m.SeesCodes) = (h.Role, h.SeesContacts, h.SeesCodes);
        }
        await db.SaveChangesAsync(ct);
        return Dto(p, caller, await db.Members.AsNoTracking().Where(m => m.UserId == p.UserId && own.Contains(m.HouseId)).ToListAsync(ct));
    }

    /// <summary>Takes all houses from someone. It counts from their next request on. An invitation that is still open for them goes too.</summary>
    public async Task<Outcome<Done>> RemoveAsync(Caller caller, Guid id, CancellationToken ct)
    {
        if (await People(caller).AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } person)
        {
            return Outcome.Missing;
        }
        await db.CloseInvitationsAsync(person.OwnerId, person.Email.Text, time.GetUtcNow(), ct);
        // The database takes the houses away together with the person.
        await People(caller).Where(p => p.Id == id).ExecuteDeleteAsync(ct);
        return Outcome.Done;
    }

    /// <summary>Who looked at which code, the latest first.</summary>
    public async Task<Outcome<PageOf<CodeViewDto>>> CodeViewsAsync(Caller caller, int? page, int? pageSize, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks;
        }
        IQueryable<Guid> houses = access.Houses(caller, HouseAction.ReadCodes).Select(h => h.Id);
        (List<CodeView> rows, int total) = await db.CodeViews.AsNoTracking().Where(v => houses.Contains(v.HouseId))
            .OrderByDescending(v => v.At).ThenBy(v => v.Id).PageAsync(page, pageSize, ct);
        Dictionary<string, string> people = await db.NamesAsync(caller, ct);
        List<Guid?> ids = [.. rows.Select(v => v.CodeId).Distinct()];
        Dictionary<Guid, string> codes = (await db.Codes.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(ct)).ToDictionary(c => c.Id, c => c.Label.Text);
        return new PageOf<CodeViewDto>([.. rows.Select(v => new CodeViewDto(
            v.Id, v.HouseId, people.GetValueOrDefault(v.UserId), v.CodeId is { } c ? codes.GetValueOrDefault(c) : null, v.At))], total);
    }

    private IQueryable<TeamPerson> People(Caller caller) => db.TeamPeople.OwnedBy(caller.Id, db.OwnersWith(caller));

    private static TeamPersonDto Dto(TeamPerson p, Caller caller, IEnumerable<HouseMember> houses) => new(
        p.Id, p.Ownership(caller), p.Name?.Text, p.Email.Text, [.. houses.OrderBy(m => m.AddedAt).ThenBy(m => m.HouseId).Select(m => new MemberHouse(m.HouseId, m.Role, m.SeesContacts, m.SeesCodes))], p.AddedAt);
}

/// <summary>What several use cases need to know of the people who help an owner.</summary>
internal static class TeamQueries
{
    /// <summary>What the caller calls each of them, and each who owns with them, by user.</summary>
    public static async Task<Dictionary<string, string>> NamesAsync(this RealEstateDbContext db, Caller caller, CancellationToken ct)
    {
        IQueryable<string> together = db.OwnersWith(caller);
        Dictionary<string, string> names = (await db.CoOwners.AsNoTracking().OwnedByAny(together).Where(c => c.UserId != caller.Id).ToListAsync(ct))
            .GroupBy(c => c.UserId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Email.Text, StringComparer.Ordinal);
        foreach (TeamPerson p in await db.TeamPeople.AsNoTracking().OwnedBy(caller.Id, together).OrderByDescending(p => p.AddedAt).ToListAsync(ct))
        {
            names[p.UserId] = p.Called();
        }
        return names;
    }

    public static InvitationDto Dto(this Invitation i, Caller caller) => new(
        i.Id, i.Ownership(caller), i.Email.Text, i.Name?.Text, i.Role, [.. i.Houses.Select(h => h.HouseId).Order()], i.SeesContacts, i.SeesCodes, i.CreatedAt, i.ExpiresAt);

    /// <summary>An address in the one way it is compared; null: it is none.</summary>
    public static string? Address(string? email) =>
        email?.Trim() is { Length: > 2 and <= 254 } e && MailAddress.TryCreate(e, out MailAddress? a) && a.Address == e ? e.ToLowerInvariant() : null;

    /// <summary>Takes back the open invitations to an address. The addresses are encrypted, so they are compared here; an owner has few.</summary>
    public static async Task CloseInvitationsAsync(this RealEstateDbContext db, string owner, string email, DateTimeOffset now, CancellationToken ct)
    {
        List<Invitation> open = await db.Invitations.AsNoTracking().OwnedBy(owner).Where(i => i.ClosedAt == null && i.ExpiresAt > now).ToListAsync(ct);
        List<Guid> ids = [.. open.Where(i => i.Email.Text == email).Select(i => i.Id)];
        await db.Invitations.OwnedBy(owner).Where(i => ids.Contains(i.Id) && i.ClosedAt == null).ExecuteUpdateAsync(u => u.SetProperty(i => i.ClosedAt, now), ct);
    }
}
