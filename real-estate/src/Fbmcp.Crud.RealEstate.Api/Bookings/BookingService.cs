// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The stays of one house. A booking that is not cancelled may not share a night with another one or with a tenancy: 409.
/// A booking that came from a platform changes only there; here it takes the owner's notes.
/// </summary>
internal sealed class BookingService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    public const int MaxNights = 366;
    private const int MaxNotes = 4000;
    private const string Forgotten = "The details of this guest were deleted, so none can be added. The other details can change.";

    public async Task<Outcome<PageOf<BookingDto>>> ListAsync(
        Caller caller, Guid houseId, DateOnly? from, DateOnly? to, int? page, int? pageSize, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ReadStays, ct))
        {
            return Outcome.Missing;
        }
        IQueryable<Booking> q = db.Bookings.AsNoTracking().Where(b => b.HouseId == houseId);
        if (from is { } f)
        {
            q = q.Where(b => b.CheckOut > f);
        }
        if (to is { } t)
        {
            q = q.Where(b => b.CheckIn < t);
        }
        (List<Booking> rows, int total) = await q.OrderByDescending(b => b.CheckIn).ThenBy(b => b.Id).PageAsync(page, pageSize, ct);
        HashSet<Guid> doubled = await db.DoubleBooked(houseId, rows, ct);
        return new PageOf<BookingDto>([.. rows.Select(b => b.Dto(doubled.Contains(b.Id)))], total);
    }

    public async Task<Outcome<BookingDto>> CreateAsync(Caller caller, Guid houseId, BookingInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeStays, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (body.Status != BookingStatus.Cancelled && await db.Clash(houseId, null, body.CheckIn, body.CheckOut, ct) is { } clash)
        {
            return Outcome.Refused(clash);
        }
        DateTimeOffset now = time.GetUtcNow();
        var b = new Booking { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(b, body, now);
        db.Bookings.Add(b);
        await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
        await db.SaveStayAsync(b, now, ct);
        await tx.CommitAsync(ct);
        return b.Dto();
    }

    public async Task<Outcome<BookingDto>> UpdateAsync(Caller caller, Guid houseId, Guid id, BookingInput body, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeStays, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct) is not { } b)
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        bool platform = b.ExternalId is not null;
        if (b.ForgottenAt is not null && (!string.IsNullOrWhiteSpace(body.Notes) || (!platform && (body.GuestName.Trim() != b.Guest || body.Contact is { Email.Length: > 0 } or { Phone.Length: > 0 }))))
        {
            return Outcome.Refused(Forgotten);
        }
        Checks checks = platform ? new Checks().MaxLength("notes", body.Notes, MaxNotes) : Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (platform)
        {
            b.Notes = Notes(body);
            b.UpdatedAt = now;
        }
        else
        {
            // Nights it already holds stay its own, also when a platform sold them too: its other details can change.
            bool more = b.Status == BookingStatus.Cancelled || body.CheckIn < b.CheckIn || body.CheckOut > b.CheckOut;
            if (more && body.Status != BookingStatus.Cancelled && await db.Clash(houseId, id, body.CheckIn, body.CheckOut, ct) is { } clash)
            {
                return Outcome.Refused(clash);
            }
            await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
            Apply(b, body, now);
            await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
        }
        await db.SaveStayAsync(b, now, ct);
        bool doubled = (await db.DoubleBooked(houseId, [b], ct)).Contains(b.Id);
        await tx.CommitAsync(ct);
        return b.Dto(doubled);
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeStays, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct) is not { } b)
        {
            return Outcome.Missing;
        }
        if (b.ExternalId is not null)
        {
            return Outcome.Refused($"This booking belongs to {b.Source}. Cancel it there.");
        }
        await db.LockPeopleOf(houseId, ct);
        db.Bookings.Remove(b);
        await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
        await db.SaveChangesAsync(ct);
        await db.ForgetAsync([b.PersonId], ct);
        await tx.CommitAsync(ct);
        return Outcome.Done;
    }

    private static Checks Check(BookingInput i) => new Checks()
        .Required("guestName", i.GuestName, 200)
        .That(i.CheckOut > i.CheckIn, "checkOut", "Must be after the check-in day.")
        .That(i.CheckOut.DayNumber - i.CheckIn.DayNumber <= MaxNights, "checkOut", $"At most {MaxNights} nights.")
        .Range("guests", i.Guests, 1, 100)
        .Defined("channel", i.Channel)
        .Defined("status", i.Status)
        .Range("grossAmount", i.GrossAmount, 0m, 10_000_000m)
        .Range("fees", i.Fees, 0m, 10_000_000m)
        .That(i.Fees <= i.GrossAmount, "fees", "Cannot be more than the gross amount.")
        .MaxLength("notes", i.Notes, MaxNotes)
        .Contact(i.Contact);

    private static string? Notes(BookingInput i) => string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;

    private static void Apply(Booking b, BookingInput i, DateTimeOffset now)
    {
        b.GuestName = i.GuestName.Trim();
        b.CheckIn = i.CheckIn;
        b.CheckOut = i.CheckOut;
        b.Guests = i.Guests;
        b.Channel = i.Channel;
        b.GrossAmount = i.GrossAmount;
        b.Fees = i.Fees;
        b.Status = i.Status;
        b.Notes = Notes(i);
        if (i.Contact is { } c)
        {
            b.GuestEmail = PersonMarks.Given(c.Email);
            b.GuestPhone = PersonMarks.Given(c.Phone);
        }
        b.UpdatedAt = now;
    }
}
