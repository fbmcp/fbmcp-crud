// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

/// <summary>Everything kept about one guest or tenant, for the person themselves. What was said in messages is in fbmcp-messages.</summary>
public sealed record GuestCopyDto(IReadOnlyList<GuestStayDto> Stays);

/// <param name="Reviews">What they wrote about this stay.</param>
/// <param name="Payments">For a tenancy, the rents that were paid.</param>
public sealed record GuestStayDto(
    Guid Id, StayKind Kind, string House, string? Name, string? Email, string? Phone, DateOnly From, DateOnly? To, int? Guests, string? Status,
    string? Platform, string? ReservationCode, string? PlatformNotes, string? Notes, decimal Amount, decimal? Deposit, string Currency,
    DateTimeOffset AddedAt, IReadOnlyList<GuestReviewDto> Reviews, IReadOnlyList<GuestPaymentDto> Payments);

public sealed record GuestReviewDto(string Platform, string? Name, string? Text, decimal? Score, DateTimeOffset WrittenAt, string? Reply);

public sealed record GuestPaymentDto(DateOnly Date, decimal Amount, string? Description);

/// <summary>What an owner does when a guest asks for a copy of what is known about them, or wants it deleted.</summary>
internal sealed class GuestRights(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    public async Task<Outcome<GuestCopyDto>> CopyAsync(Caller caller, StayKind kind, Guid houseId, Guid id, CancellationToken ct)
    {
        if (await PersonAsync(caller, HouseAction.ReadPeople, kind, houseId, id, ct) is not { } person)
        {
            return Outcome.Missing;
        }
        var bookings = await db.Bookings.AsNoTracking().Where(b => b.PersonId == person)
            .Select(b => new { Stay = b, b.House!.Name, b.House.Currency }).ToListAsync(ct);
        var tenancies = await db.Tenancies.AsNoTracking().Where(t => t.PersonId == person)
            .Select(t => new { Stay = t, t.House!.Name, t.House.Currency }).ToListAsync(ct);
        List<Guid> stays = [.. bookings.Select(b => b.Stay.Id)], lets = [.. tenancies.Select(t => t.Stay.Id)];
        ILookup<Guid, Review> reviews = (await db.Reviews.AsNoTracking().Where(r => stays.Contains(r.BookingId!.Value)).OrderBy(r => r.WrittenAt).ToListAsync(ct)).ToLookup(r => r.BookingId!.Value);
        ILookup<Guid, LedgerEntry> paid = (await db.Ledger.AsNoTracking().Where(e => lets.Contains(e.TenancyId!.Value)).OrderBy(e => e.Date).ToListAsync(ct)).ToLookup(e => e.TenancyId!.Value);
        return new GuestCopyDto(
        [
            .. bookings.Select(x => new GuestStayDto(
                    x.Stay.Id, StayKind.Booking, x.Name, x.Stay.GuestName?.Text, x.Stay.GuestEmail?.Text, x.Stay.GuestPhone?.Text, x.Stay.CheckIn, x.Stay.CheckOut, x.Stay.Guests,
                    x.Stay.Status.ToString(), x.Stay.Source, x.Stay.ReservationCode?.Text, x.Stay.PlatformNotes?.Text, x.Stay.Notes?.Text, x.Stay.GrossAmount, null,
                    x.Stay.Currency ?? x.Currency, x.Stay.CreatedAt,
                    [.. reviews[x.Stay.Id].Select(r => new GuestReviewDto(r.Platform, r.GuestName?.Text, r.Text?.Text, r.Score, r.WrittenAt, r.Reply?.Text))], []))
                .Concat(tenancies.Select(x => new GuestStayDto(
                    x.Stay.Id, StayKind.Tenancy, x.Name, x.Stay.TenantName?.Text, x.Stay.TenantEmail?.Text, x.Stay.TenantPhone?.Text, x.Stay.StartsOn, x.Stay.EndsOn, null,
                    null, null, null, null, x.Stay.Notes?.Text, x.Stay.MonthlyRent, x.Stay.Deposit, x.Currency, x.Stay.CreatedAt, [],
                    [.. paid[x.Stay.Id].Select(e => new GuestPaymentDto(e.Date, e.Amount, e.Description?.Text))])))
                .OrderByDescending(s => s.From).ThenBy(s => s.Id),
        ]);
    }

    /// <summary>Deletes the person out of all their stays with this owner.</summary>
    public async Task<Outcome<Done>> EraseAsync(Caller caller, StayKind kind, Guid houseId, Guid id, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        if (await access.Houses(caller, HouseAction.ChangePeople).Where(h => h.Id == houseId).Select(h => h.OwnerId).FirstOrDefaultAsync(ct) is not { } owner)
        {
            return Outcome.Missing;
        }
        IQueryable<Guid> mine = access.Houses(caller, HouseAction.ChangePeople).OwnedBy(owner).Select(h => h.Id);
        // In one order, so that two of them never wait for each other, and before the people as everywhere.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM houses WHERE owner_id = {owner} ORDER BY id FOR NO KEY UPDATE", ct);
        await db.LockPeople(owner, ct);
        // Given to other owners just before it was held: then it is none of this owner's any more.
        if (!await mine.ContainsAsync(houseId, ct) || await PersonAsync(caller, HouseAction.ChangePeople, kind, houseId, id, ct) is not { } person)
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        DateOnly today = time.Today();
        if (await db.Bookings.AnyAsync(b => b.PersonId == person && b.Status != BookingStatus.Cancelled && b.CheckOut >= today, ct)
            || await db.Tenancies.AnyAsync(t => t.PersonId == person && (t.EndsOn == null || t.EndsOn >= today), ct))
        {
            return Outcome.Refused("This guest has a stay that is not over. Delete their details after they have left.");
        }
        await db.EraseStaysAsync(
            await db.Bookings.Where(b => b.PersonId == person && mine.Contains(b.HouseId)).Select(b => b.Id).ToListAsync(ct),
            await db.Tenancies.Where(t => t.PersonId == person && mine.Contains(t.HouseId)).Select(t => t.Id).ToListAsync(ct), now, ct);
        await tx.CommitAsync(ct);
        return Outcome.Done;
    }

    private async Task<Guid?> PersonAsync(Caller caller, HouseAction action, StayKind kind, Guid houseId, Guid id, CancellationToken ct) =>
        !await access.MayAsync(caller, houseId, action, ct) ? null
        : kind == StayKind.Booking ? await db.Bookings.Where(b => b.Id == id && b.HouseId == houseId).Select(b => (Guid?)b.PersonId).FirstOrDefaultAsync(ct)
        : await db.Tenancies.Where(t => t.Id == id && t.HouseId == houseId).Select(t => (Guid?)t.PersonId).FirstOrDefaultAsync(ct);
}
