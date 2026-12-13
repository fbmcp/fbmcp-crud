// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The stays of one house. Two bookings that are not cancelled may not share a night: the second is 409.
/// </summary>
internal static class BookingEndpoints
{
    public const int MaxNights = 366;
    public const int MaxListed = 2000;

    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/bookings").WithTags("Bookings");
        g.MapGet("", List).WithName("listBookings");
        g.MapPost("", Create).WithName("createBooking");
        g.MapPut("/{id:guid}", Update).WithName("updateBooking");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteBooking");
    }

    /// <param name="from">Only stays that end after this day.</param>
    /// <param name="to">Only stays that start before this day.</param>
    private static async Task<Results<Ok<List<BookingDto>>, NotFound>> List(
        Guid houseId, DateOnly? from, DateOnly? to, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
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
        List<Booking> rows = await q.OrderBy(b => b.CheckIn).Take(MaxListed).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(b => b.Dto()).ToList());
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
        if (await Clash(db, houseId, null, body, ct) is { } clash)
        {
            return TypedResults.Conflict(clash);
        }
        DateTimeOffset now = time.GetUtcNow();
        var b = new Booking { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(b, body, now);
        db.Bookings.Add(b);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/houses/{houseId}/bookings/{b.Id}", b.Dto());
    }

    private static async Task<Results<Ok<BookingDto>, ValidationProblem, NotFound, Conflict<string>>> Update(
        Guid houseId, Guid id, BookingInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct)
            || await db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.HouseId == houseId, ct) is not { } b)
        {
            return TypedResults.NotFound();
        }
        if (await Clash(db, houseId, id, body, ct) is { } clash)
        {
            return TypedResults.Conflict(clash);
        }
        Apply(b, body, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(b.Dto());
    }

    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        int n = await db.Bookings.Where(b => b.Id == id && b.HouseId == houseId).ExecuteDeleteAsync(ct);
        return n == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    /// <summary>Why <paramref name="i"/> cannot be booked, or null. A cancelled booking blocks nothing.</summary>
    private static async Task<string?> Clash(RealEstateDbContext db, Guid houseId, Guid? self, BookingInput i, CancellationToken ct)
    {
        if (i.Status == BookingStatus.Cancelled)
        {
            return null;
        }
        Booking? other = await db.Bookings.AsNoTracking()
            .Where(b => b.HouseId == houseId && b.Id != self && b.Status != BookingStatus.Cancelled
                        && b.CheckIn < i.CheckOut && i.CheckIn < b.CheckOut)
            .OrderBy(b => b.CheckIn)
            .FirstOrDefaultAsync(ct);
        return other is null
            ? null
            : $"These nights overlap the booking of {other.GuestName} ({other.CheckIn:yyyy-MM-dd} to {other.CheckOut:yyyy-MM-dd}).";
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
        .MaxLength("notes", i.Notes, 4000);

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
        b.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;
        b.UpdatedAt = now;
    }
}
