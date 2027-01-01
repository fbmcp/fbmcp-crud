// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Linq.Expressions;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// Who stays: how to reach them, their other stays, and whether someone else is the same person. It is read for one
/// booking or tenancy at a time, so lists never carry a contact detail.
/// </summary>
internal sealed class PeopleService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    /// <summary>How many others are suggested as the same person.</summary>
    private const int MostSuggested = 3;

    public async Task<Outcome<StayContactDto>> ContactAsync(Caller caller, StayKind kind, Guid houseId, Guid id, CancellationToken ct) =>
        await Find(caller, HouseAction.ReadPeople, kind, houseId, id, ct) is { } stay ? await Dto(stay, ct) : Outcome.Missing;

    public async Task<Outcome<StayContactDto>> SameAsync(
        Caller caller, StayKind kind, Guid houseId, Guid id, SamePersonInput body, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangePeople, ct))
        {
            return Outcome.Missing;
        }
        string owner = await db.LockPeopleOf(houseId, ct);
        // One guest is known to one owner: a stay at a house with other owners is never the same person's.
        IQueryable<House> mine = access.Houses(caller, HouseAction.ChangePeople).OwnedBy(owner);
        if (await Find(caller, HouseAction.ChangePeople, kind, houseId, id, ct) is not { } stay
            || await db.Bookings.Where(b => b.Id == body.StayId && mine.Any(h => h.Id == b.HouseId)).Select(b => (Guid?)b.PersonId)
                .Concat(db.Tenancies.Where(t => t.Id == body.StayId && mine.Any(h => h.Id == t.HouseId)).Select(t => (Guid?)t.PersonId))
                .FirstOrDefaultAsync(ct) is not { } other)
        {
            return Outcome.Missing;
        }
        if (other != stay.PersonId)
        {
            await Move(b => b.PersonId == other, t => t.PersonId == other, m => m.PersonId == other, stay.PersonId, ct);
            await db.ForgetAsync([other], ct);
        }
        await tx.CommitAsync(ct);
        return await Dto(stay, ct);
    }

    public async Task<Outcome<StayContactDto>> OtherAsync(Caller caller, StayKind kind, Guid houseId, Guid id, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangePeople, ct))
        {
            return Outcome.Missing;
        }
        string owner = await db.LockPeopleOf(houseId, ct);
        if (await Find(caller, HouseAction.ChangePeople, kind, houseId, id, ct) is not { } stay)
        {
            return Outcome.Missing;
        }
        Guid before = stay.PersonId;
        var person = new Person { Id = Guid.CreateVersion7(), OwnerId = owner, CreatedAt = time.GetUtcNow() };
        db.People.Add(person);
        await db.SaveChangesAsync(ct);
        await Move(b => b.Id == id, t => t.Id == id, m => m.BookingId == id || m.TenancyId == id, person.Id, ct);
        await db.ForgetAsync([before], ct);
        await tx.CommitAsync(ct);
        stay.PersonId = person.Id;
        return await Dto(stay, ct);
    }

    private async Task Move(
        Expression<Func<Booking, bool>> bookings, Expression<Func<Tenancy, bool>> tenancies,
        Expression<Func<PersonMark, bool>> marks, Guid person, CancellationToken ct)
    {
        await db.Bookings.Where(bookings).ExecuteUpdateAsync(u => u.SetProperty(b => b.PersonId, person), ct);
        await db.Tenancies.Where(tenancies).ExecuteUpdateAsync(u => u.SetProperty(t => t.PersonId, person), ct);
        await db.PersonMarks.Where(marks).ExecuteUpdateAsync(u => u.SetProperty(m => m.PersonId, person), ct);
    }

    private async Task<IStay?> Find(Caller caller, HouseAction action, StayKind kind, Guid houseId, Guid id, CancellationToken ct) =>
        !await access.MayAsync(caller, houseId, action, ct) ? null
        : kind == StayKind.Booking ? await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct)
        : await db.Tenancies.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct);

    private async Task<StayContactDto> Dto(IStay stay, CancellationToken ct)
    {
        (string? email, string? message) = stay switch
        {
            Booking b => (b.GuestEmail?.Text, b.PlatformNotes?.Text),
            Tenancy t => (t.TenantEmail?.Text, null),
            _ => (null, null),
        };
        List<Guid> maybe = await Similar(stay, await db.OwnerOfAsync(stay.HouseId, ct), ct);
        List<(Guid Person, OtherStayDto Stay)> stays = await Stays([stay.PersonId, .. maybe], ct);
        return new StayContactDto(
            stay.Code, email, stay.Phone, message,
            [.. stays.Where(s => s.Person == stay.PersonId && s.Stay.Id != stay.Id).Select(s => s.Stay)],
            [.. maybe.Select(p => stays.First(s => s.Person == p).Stay)]);
    }

    /// <summary>
    /// The others with the same phone or email first, then those with the same full name. One word is no full name: a
    /// platform may give "Guest", or a first name only.
    /// </summary>
    private async Task<List<Guid>> Similar(IStay stay, string owner, CancellationToken ct)
    {
        List<PersonMark> marks = [.. PersonMarks.Of(stay, await db.OwnerKeyAsync(owner, ct)).Where(m => m.Name is null || m.Name.Text.Contains(' ', StringComparison.Ordinal))];
        string? Value(PersonMarkKind kind) => marks.Find(m => m.Kind == kind)?.Fingerprint;
        string? name = Value(PersonMarkKind.Name), phone = Value(PersonMarkKind.Phone), email = Value(PersonMarkKind.Email);
        return await db.PersonMarks.OwnedBy(owner).AsNoTracking()
            .Where(m => m.PersonId != stay.PersonId
                        && ((m.Kind == PersonMarkKind.Name && m.Fingerprint == name) || (m.Kind == PersonMarkKind.Phone && m.Fingerprint == phone)
                            || (m.Kind == PersonMarkKind.Email && m.Fingerprint == email)))
            .GroupBy(m => m.PersonId)
            .OrderByDescending(g => g.Max(m => m.Kind == PersonMarkKind.Name ? 0 : 1)).ThenByDescending(g => g.Key)
            .Select(g => g.Key).Take(MostSuggested).ToListAsync(ct);
    }

    /// <summary>All stays of some people, the latest first.</summary>
    private async Task<List<(Guid Person, OtherStayDto Stay)>> Stays(List<Guid> people, CancellationToken ct)
    {
        var bookings = await db.Bookings.AsNoTracking().Where(b => people.Contains(b.PersonId))
            .Select(b => new { Booking = b, House = b.House!.Name }).ToListAsync(ct);
        var tenancies = await db.Tenancies.AsNoTracking().Where(t => people.Contains(t.PersonId))
            .Select(t => new { Tenancy = t, House = t.House!.Name }).ToListAsync(ct);
        return
        [
            .. bookings.Select(x => (Person: x.Booking.PersonId, Stay: new OtherStayDto(
                    x.Booking.Id, StayKind.Booking, x.Booking.HouseId, x.House, x.Booking.Guest, x.Booking.CheckIn, x.Booking.CheckOut, x.Booking.Status == BookingStatus.Cancelled)))
                .Concat(tenancies.Select(x => (Person: x.Tenancy.PersonId, Stay: new OtherStayDto(
                    x.Tenancy.Id, StayKind.Tenancy, x.Tenancy.HouseId, x.House, x.Tenancy.Tenant, x.Tenancy.StartsOn, x.Tenancy.EndsOn, false))))
                .OrderByDescending(s => s.Stay.From).ThenBy(s => s.Stay.Id),
        ];
    }
}
