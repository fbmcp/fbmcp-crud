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

/// <summary>A user's houses. Another user's house is 404, never 403, so its existence never shows.</summary>
internal static class HouseEndpoints
{
    /// <summary>How many houses one user may hold, archived ones included.</summary>
    public const int MaxPerOwner = 500;

    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses").WithTags("Houses");
        g.MapGet("", List).WithName("listHouses");
        g.MapPost("", Create).WithName("createHouse");
        g.MapGet("/{id:guid}", Get).WithName("getHouse");
        g.MapPut("/{id:guid}", Update).WithName("updateHouse");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteHouse");
    }

    /// <summary>The house <paramref name="id"/> when <paramref name="user"/> owns it; null otherwise.</summary>
    public static Task<House?> Owned(this RealEstateDbContext db, ClaimsPrincipal user, Guid id, CancellationToken ct)
    {
        string owner = user.OwnerId();
        return db.Houses.FirstOrDefaultAsync(p => p.Id == id && p.OwnerId == owner, ct);
    }

    /// <summary>Whether <paramref name="user"/> owns the house <paramref name="id"/>.</summary>
    public static Task<bool> Owns(this RealEstateDbContext db, ClaimsPrincipal user, Guid id, CancellationToken ct)
    {
        string owner = user.OwnerId();
        return db.Houses.AnyAsync(p => p.Id == id && p.OwnerId == owner, ct);
    }

    /// <param name="archived">True: only archived houses; false: only active ones; absent: all.</param>
    private static async Task<Ok<List<HouseDto>>> List(bool? archived, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        string owner = user.OwnerId();
        IQueryable<House> q = db.Houses.AsNoTracking().Where(p => p.OwnerId == owner);
        if (archived is { } a)
        {
            q = q.Where(p => p.Archived == a);
        }
        List<House> rows = await q.OrderBy(p => p.Name).ThenBy(p => p.CreatedAt).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(p => p.Dto()).ToList());
    }

    private static async Task<Results<Ok<HouseDto>, NotFound>> Get(Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct) =>
        await db.Owned(user, id, ct) is { } p ? TypedResults.Ok(p.Dto()) : TypedResults.NotFound();

    private static async Task<Results<Created<HouseDto>, ValidationProblem, Conflict<string>>> Create(
        HouseInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        string owner = user.OwnerId();
        if (await db.Houses.CountAsync(p => p.OwnerId == owner, ct) >= MaxPerOwner)
        {
            return TypedResults.Conflict($"At most {MaxPerOwner} houses per user.");
        }
        DateTimeOffset now = time.GetUtcNow();
        var p = new House { Id = Guid.CreateVersion7(), OwnerId = owner, CreatedAt = now };
        Apply(p, body, now);
        db.Houses.Add(p);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/houses/{p.Id}", p.Dto());
    }

    private static async Task<Results<Ok<HouseDto>, ValidationProblem, NotFound>> Update(
        Guid id, HouseInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        await using IDbContextTransaction tx = await db.LockCalendar(id, ct);
        if (await db.Owned(user, id, ct) is not { } p)
        {
            return TypedResults.NotFound();
        }
        (decimal? rate, int? minNights, string currency) = (p.NightlyRate, p.MinNights, p.Currency);
        Apply(p, body, time.GetUtcNow());
        if (await db.Channels.FirstOrDefaultAsync(c => c.HouseId == id, ct) is { } link)
        {
            // Not saved when something is missing: the platforms would go on selling a house they cannot reach.
            checks = link.State == ChannelLinkState.Open ? ChannelHouse.Missing(p) : checks;
            checks.That(p.Currency == currency, "currency", "The booking platforms already use this currency, so it cannot change.");
            if (!checks.Ok)
            {
                return checks.Problem();
            }
            if (link.State == ChannelLinkState.Open)
            {
                link.DetailsChanged = link.PropertyId is not null;
                (link.Attempts, link.RetryAt) = (0, null);
                if (p.NightlyRate != rate || p.MinNights != minNights)
                {
                    db.QueueAll(id, ChannelChangeKind.Prices);
                }
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(p.Dto());
    }

    /// <summary>Deletes the house with its bookings, tenancies, prices, maintenance and ledger. Archive it to keep its history.
    /// A house that the platforms still sell is taken off them first: 409.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> Delete(Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        string owner = user.OwnerId();
        await using IDbContextTransaction tx = await db.LockCalendar(id, ct);
        if (!await db.Owns(user, id, ct))
        {
            return TypedResults.NotFound();
        }
        if (await db.Channels.AnyAsync(c => c.HouseId == id && (c.State == ChannelLinkState.Open || db.ChannelChanges.Any(x => x.HouseId == id)), ct))
        {
            return TypedResults.Conflict("The booking platforms can still sell this house. Take it off them first, and wait until they know.");
        }
        await db.Houses.Where(p => p.Id == id && p.OwnerId == owner).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static Checks Check(HouseInput i) => new Checks()
        .Required("name", i.Name, 200)
        .MaxLength("address", i.Address, 400)
        .MaxLength("postcode", i.Postcode, 16)
        .MaxLength("placeId", i.PlaceId, 100)
        .That(i.Currency is { Length: 3 } c && c.All(char.IsAsciiLetterUpper), "currency", "A currency code such as AED or EUR.")
        .Defined("sizeUnit", i.SizeUnit)
        .Range("currentValue", i.CurrentValue, 0m, 1_000_000_000m)
        .MaxLength("neighbourhood", i.Neighbourhood, 100)
        .MaxLength("city", i.City, 100)
        .MaxLength("country", i.Country, 100)
        .Defined("type", i.Type)
        .Defined("tenure", i.Tenure)
        .Defined("rentalMode", i.RentalMode)
        .Range("bedrooms", i.Bedrooms, 0, 100)
        .Range("bathrooms", i.Bathrooms, 0, 100)
        .Range("squareFeet", i.SquareFeet, 1, 1_000_000)
        .Range("yearBuilt", i.YearBuilt, 1000, 2100)
        .Range("purchasePrice", i.PurchasePrice, 0m, 1_000_000_000m)
        .Range("nightlyRate", i.NightlyRate, 0m, 1_000_000m)
        .Range("monthlyRent", i.MonthlyRent, 0m, 10_000_000m)
        .Range("minNights", i.MinNights, 1, BookingEndpoints.MaxNights)
        .Range("maxGuests", i.MaxGuests, 1, 100)
        .That(string.IsNullOrWhiteSpace(i.TimeZone) || TimeZoneInfo.TryFindSystemTimeZoneById(i.TimeZone, out _), "timeZone", "A time zone such as Asia/Dubai.")
        .MaxLength("timeZone", i.TimeZone, 64)
        .MaxLength("contactEmail", i.ContactEmail, 254)
        .MaxLength("contactPhone", i.ContactPhone, 40)
        .That(i.Latitude is null or (>= -90 and <= 90), "latitude", "Between -90 and 90.")
        .That(i.Longitude is null or (>= -180 and <= 180), "longitude", "Between -180 and 180.")
        .That(i.Latitude is null == i.Longitude is null, "longitude", "Give both the latitude and the longitude, or neither.")
        .MaxLength("notes", i.Notes, 4000);

    private static void Apply(House p, HouseInput i, DateTimeOffset now)
    {
        p.Name = i.Name.Trim();
        p.Address = i.Address?.Trim() ?? "";
        p.Postcode = i.Postcode?.Trim().ToUpperInvariant() ?? "";
        p.PlaceId = Blank(i.PlaceId);
        p.Currency = i.Currency!;
        p.SizeUnit = i.SizeUnit;
        p.CurrentValue = i.CurrentValue;
        p.Neighbourhood = Blank(i.Neighbourhood);
        p.City = Blank(i.City);
        p.Country = Blank(i.Country);
        p.Type = i.Type;
        p.Tenure = i.Tenure;
        p.Bedrooms = i.Bedrooms;
        p.Bathrooms = i.Bathrooms;
        p.SquareFeet = i.SquareFeet;
        p.YearBuilt = i.YearBuilt;
        p.PurchasePrice = i.PurchasePrice;
        p.PurchaseDate = i.PurchaseDate;
        p.RentalMode = i.RentalMode;
        p.NightlyRate = i.NightlyRate;
        p.MonthlyRent = i.MonthlyRent;
        p.MinNights = i.MinNights;
        p.MaxGuests = i.MaxGuests;
        p.TimeZone = Blank(i.TimeZone);
        p.ContactEmail = Blank(i.ContactEmail);
        p.ContactPhone = Blank(i.ContactPhone);
        p.Latitude = i.Latitude;
        p.Longitude = i.Longitude;
        p.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;
        p.Archived = i.Archived;
        p.UpdatedAt = now;
    }

    /// <summary>The trimmed text, or null when there is none.</summary>
    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
