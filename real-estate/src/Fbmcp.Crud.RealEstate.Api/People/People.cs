// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// Which stays are one person's. A stay joins someone known only when their phone or email is the same and the names
/// agree: a family shares a phone, and many people share a name. Everything else is the owner's decision.
/// </summary>
internal static class People
{
    /// <summary>No vowels, so no words, and nothing that looks like something else.</summary>
    private const string CodeLetters = "23456789BCDFGHJKMNPQRSTVWXZ";

    /// <summary>
    /// Holds an owner's people until the transaction ends. It is taken after the house's calendar and before the first
    /// write to a booking or a tenancy, so that two saves never wait for each other.
    /// </summary>
    public static Task LockPeople(this RealEstateDbContext db, string owner, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({owner}, 1))", ct);

    /// <summary>Holds the people of a house's owner. The caller holds the house's calendar, so the owner stays the same.</summary>
    /// <returns>The owner.</returns>
    public static async Task<string> LockPeopleOf(this RealEstateDbContext db, Guid house, CancellationToken ct)
    {
        string owner = await db.OwnerOfAsync(house, ct);
        await db.LockPeople(owner, ct);
        return owner;
    }

    /// <summary>Saves everything, with <paramref name="stay"/> linked to its person. Needs a transaction.</summary>
    public static async Task SaveStayAsync(this RealEstateDbContext db, IStay stay, DateTimeOffset now, CancellationToken ct)
    {
        if (stay.ForgottenAt is not null)
        {
            // Its person was deleted. A platform may still send the details with a later version.
            stay.Clear();
            await db.SaveChangesAsync(ct);
            return;
        }
        string owner = await db.LockPeopleOf(stay.HouseId, ct);
        if (stay.Code.Length == 0)
        {
            stay.Code = await db.NewCode(ct);
        }
        Guid? left = await db.Recognise(stay, owner, now, ct);
        await db.SaveChangesAsync(ct);
        if (left is { } person)
        {
            await db.ForgetAsync([person], ct);
        }
    }

    /// <summary>
    /// Saves a booking whose guest cannot be stored now. A new one gets a person of its own, whom
    /// <see cref="SaveStayAsync"/> recognises when the details are there. Needs a transaction.
    /// </summary>
    public static async Task SaveUnnamedAsync(this RealEstateDbContext db, Booking stay, DateTimeOffset now, CancellationToken ct)
    {
        string owner = await db.LockPeopleOf(stay.HouseId, ct);
        if (stay.Code.Length == 0)
        {
            stay.Code = await db.NewCode(ct);
        }
        if (stay.PersonId == Guid.Empty)
        {
            stay.PersonId = Added(db, owner, now);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Removes those of the people who have no stay any more.</summary>
    public static Task ForgetAsync(this RealEstateDbContext db, IReadOnlyCollection<Guid> people, CancellationToken ct) =>
        db.People.Where(p => people.Contains(p.Id) && !db.Bookings.Any(b => b.PersonId == p.Id) && !db.Tenancies.Any(t => t.PersonId == p.Id))
            .ExecuteDeleteAsync(ct);

    /// <summary>Links the stay to its person.</summary>
    /// <returns>The person it was linked to before, when that is another one.</returns>
    private static async Task<Guid?> Recognise(this RealEstateDbContext db, IStay stay, string owner, DateTimeOffset now, CancellationToken ct)
    {
        List<PersonMark> had = await db.PersonMarks.Where(m => m.BookingId == stay.Id || m.TenancyId == stay.Id).ToListAsync(ct);
        List<PersonMark> marks = PersonMarks.Of(stay, await db.OwnerKeyAsync(owner, ct));
        // Read again under the lock: the owner may have joined two people since the stay was read.
        Guid? before = had.Count > 0 ? had[0].PersonId : stay.PersonId == Guid.Empty ? null : await db.PersonOf(stay.Id, ct);
        bool sameOwner = before is not { } id || await db.People.OwnedBy(owner).AnyAsync(p => p.Id == id, ct);
        if (before is not null && sameOwner && had.Select(m => (m.Kind, m.Fingerprint)).ToHashSet().SetEquals(marks.Select(m => (m.Kind, m.Fingerprint))))
        {
            stay.PersonId = before.Value;
            return null;
        }

        Guid person = (sameOwner && before is { } b && await db.StillTheirs(b, stay.Id, had, marks, ct) ? before : null)
            ?? await db.KnownBy(marks, owner, stay.Id, ct)
            ?? (sameOwner && before is { } alone && !await db.HasOtherStays(alone, stay.Id, ct) ? before : null)
            ?? Added(db, owner, now);
        db.PersonMarks.RemoveRange(had);
        foreach (PersonMark m in marks)
        {
            m.Id = Guid.CreateVersion7();
            m.OwnerId = owner;
            m.PersonId = person;
            m.BookingId = stay is Booking ? stay.Id : null;
            m.TenancyId = stay is Tenancy ? stay.Id : null;
        }
        db.PersonMarks.AddRange(marks);
        stay.PersonId = person;
        return before == person ? null : before;
    }

    private static Guid Added(RealEstateDbContext db, string owner, DateTimeOffset now)
    {
        var p = new Person { Id = Guid.CreateVersion7(), OwnerId = owner, CreatedAt = now };
        db.People.Add(p);
        return p.Id;
    }

    /// <summary>The person of a stay as the database has it now.</summary>
    private static async Task<Guid?> PersonOf(this RealEstateDbContext db, Guid stay, CancellationToken ct) =>
        await db.Bookings.Where(b => b.Id == stay).Select(b => (Guid?)b.PersonId).SingleOrDefaultAsync(ct)
        ?? await db.Tenancies.Where(t => t.Id == stay).Select(t => (Guid?)t.PersonId).SingleOrDefaultAsync(ct);

    private static async Task<bool> HasOtherStays(this RealEstateDbContext db, Guid person, Guid stay, CancellationToken ct) =>
        await db.Bookings.AnyAsync(b => b.PersonId == person && b.Id != stay, ct)
        || await db.Tenancies.AnyAsync(t => t.PersonId == person && t.Id != stay, ct);

    /// <summary>
    /// Whether a changed stay stays with the other stays of its person: its name did not change, or it still shares
    /// something with them. A stay that is given to another guest leaves.
    /// </summary>
    private static async Task<bool> StillTheirs(
        this RealEstateDbContext db, Guid person, Guid stay, List<PersonMark> had, List<PersonMark> marks, CancellationToken ct)
    {
        if (!await db.HasOtherStays(person, stay, ct))
        {
            return false;
        }
        PersonMark? name = Of(marks, PersonMarkKind.Name);
        if (name?.Fingerprint == Of(had, PersonMarkKind.Name)?.Fingerprint)
        {
            return true;
        }
        List<PersonMark> others = await db.PersonMarks.AsNoTracking()
            .Where(m => m.PersonId == person && m.BookingId != stay && m.TenancyId != stay).ToListAsync(ct);
        return others.Any(o => o.Kind == PersonMarkKind.Name ? name is not null && PersonMarks.Agree(name.Name!.Text, o.Name!.Text)
            : marks.Any(m => m.Kind == o.Kind && m.Fingerprint == o.Fingerprint));
    }

    /// <summary>The one person with the same phone or email and a name that agrees; null when there is none, or more than one.</summary>
    private static async Task<Guid?> KnownBy(
        this RealEstateDbContext db, List<PersonMark> marks, string owner, Guid stay, CancellationToken ct)
    {
        if (Of(marks, PersonMarkKind.Name)?.Name is not { } name)
        {
            return null;
        }
        string? phone = Of(marks, PersonMarkKind.Phone)?.Fingerprint, email = Of(marks, PersonMarkKind.Email)?.Fingerprint;
        if (phone is null && email is null)
        {
            return null;
        }
        IQueryable<PersonMark> theirs = db.PersonMarks.OwnedBy(owner);
        List<PersonMark> names = await db.PersonMarks.AsNoTracking()
            .Where(n => n.Kind == PersonMarkKind.Name && n.BookingId != stay && n.TenancyId != stay
                        && theirs.Any(m => m.PersonId == n.PersonId && m.BookingId != stay && m.TenancyId != stay
                            && ((m.Kind == PersonMarkKind.Phone && m.Fingerprint == phone) || (m.Kind == PersonMarkKind.Email && m.Fingerprint == email))))
            .ToListAsync(ct);
        List<Guid> known = [.. names.Where(n => PersonMarks.Agree(name.Text, n.Name!.Text)).Select(n => n.PersonId).Distinct()];
        return known.Count == 1 ? known[0] : null;
    }

    private static PersonMark? Of(List<PersonMark> marks, PersonMarkKind kind) => marks.Find(m => m.Kind == kind);

    private static async Task<string> NewCode(this RealEstateDbContext db, CancellationToken ct)
    {
        while (true)
        {
            string c = RandomNumberGenerator.GetString(CodeLetters, 8);
            string code = $"{c[..4]}-{c[4..]}";
            if (!await db.Bookings.AnyAsync(b => b.Code == code, ct) && !await db.Tenancies.AnyAsync(t => t.Code == code, ct))
            {
                return code;
            }
        }
    }
}
