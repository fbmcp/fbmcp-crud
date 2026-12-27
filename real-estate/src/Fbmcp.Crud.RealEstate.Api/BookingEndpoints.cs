// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The stays of one house. A booking that is not cancelled may not share a night with another one or with a tenancy: 409.
/// A booking that came from a platform changes only there; here it takes the owner's notes.
/// </summary>
internal static class BookingEndpoints
{
    public const int MaxNights = 366;
    private const int MaxNotes = 4000;

    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/bookings").WithTags("Bookings");
        g.MapGet("", List).WithName("listBookings");
        g.MapPost("", Create).WithName("createBooking");
        g.MapPut("/{id:guid}", Update).WithName("updateBooking");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteBooking");
        g.MapGet("/{id:guid}/contact", Contact).WithName("getBookingContact");
    }

    /// <summary>A house's bookings, the latest stay first.</summary>
    /// <param name="from">Only stays that end after this day.</param>
    /// <param name="to">Only stays that start before this day.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<BookingDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, DateOnly? from, DateOnly? to, int? page, int? pageSize, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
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
        return TypedResults.Ok(new PageOf<BookingDto>([.. rows.Select(b => b.Dto(doubled.Contains(b.Id)))], total));
    }

    private static async Task<Results<Created<BookingDto>, ValidationProblem, NotFound, Conflict<string>>> Create(
        Guid houseId, BookingInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (body.Status != BookingStatus.Cancelled && await db.Clash(houseId, null, body.CheckIn, body.CheckOut, ct) is { } clash)
        {
            return TypedResults.Conflict(clash);
        }
        DateTimeOffset now = time.GetUtcNow();
        var b = new Booking { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(b, body, now);
        db.Bookings.Add(b);
        await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/v1/houses/{houseId}/bookings/{b.Id}", b.Dto());
    }

    /// <summary>Replaces the booking. Of a platform's booking (one with a <c>source</c>) only the notes are replaced.</summary>
    private static async Task<Results<Ok<BookingDto>, ValidationProblem, NotFound, Conflict<string>>> Update(
        Guid houseId, Guid id, BookingInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct) is not { } b)
        {
            return TypedResults.NotFound();
        }
        bool platform = b.ExternalId is not null;
        Checks checks = platform ? new Checks().MaxLength("notes", body.Notes, MaxNotes) : Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (platform)
        {
            b.Notes = Notes(body);
            b.UpdatedAt = time.GetUtcNow();
        }
        else
        {
            // Nights it already holds stay its own, also when a platform sold them too: its other details can change.
            bool more = b.Status == BookingStatus.Cancelled || body.CheckIn < b.CheckIn || body.CheckOut > b.CheckOut;
            if (more && body.Status != BookingStatus.Cancelled && await db.Clash(houseId, id, body.CheckIn, body.CheckOut, ct) is { } clash)
            {
                return TypedResults.Conflict(clash);
            }
            await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
            Apply(b, body, time.GetUtcNow());
            await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
        }
        await db.SaveChangesAsync(ct);
        bool doubled = (await db.DoubleBooked(houseId, [b], ct)).Contains(b.Id);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(b.Dto(doubled));
    }

    /// <summary>Deletes a booking that was entered here. A platform's booking is cancelled there: 409.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct) is not { } b)
        {
            return TypedResults.NotFound();
        }
        if (b.ExternalId is not null)
        {
            return TypedResults.Conflict($"This booking belongs to {b.Source}. Cancel it there.");
        }
        db.Bookings.Remove(b);
        await db.QueueNights(houseId, b.CheckIn, b.CheckOut, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>How to reach the guest and what they wrote, when the platform gave it. It is apart from the booking, so lists never carry it.</summary>
    private static async Task<Results<Ok<BookingContactDto>, NotFound>> Contact(
        Guid houseId, Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct) =>
        await db.Owns(user, houseId, ct)
        && await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct) is { } b
            ? TypedResults.Ok(new BookingContactDto(b.GuestEmail, b.GuestPhone, b.PlatformNotes))
            : TypedResults.NotFound();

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
        .MaxLength("notes", i.Notes, MaxNotes);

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
        b.UpdatedAt = now;
    }
}
