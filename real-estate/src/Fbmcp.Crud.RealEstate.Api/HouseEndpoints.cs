// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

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
        if (await db.Owned(user, id, ct) is not { } p)
        {
            return TypedResults.NotFound();
        }
        Apply(p, body, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(p.Dto());
    }

    /// <summary>Deletes the house with its bookings, maintenance and ledger. Archive it to keep its history.</summary>
    private static async Task<Results<NoContent, NotFound>> Delete(Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        string owner = user.OwnerId();
        int n = await db.Houses.Where(p => p.Id == id && p.OwnerId == owner).ExecuteDeleteAsync(ct);
        return n == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static Checks Check(HouseInput i) => new Checks()
        .Required("name", i.Name, 200)
        .MaxLength("address", i.Address, 400)
        .Required("postcode", i.Postcode, 16)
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
        .MaxLength("notes", i.Notes, 4000);

    private static void Apply(House p, HouseInput i, DateTimeOffset now)
    {
        p.Name = i.Name.Trim();
        p.Address = i.Address?.Trim() ?? "";
        p.Postcode = i.Postcode.Trim().ToUpperInvariant();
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
        p.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;
        p.Archived = i.Archived;
        p.UpdatedAt = now;
    }

    /// <summary>The trimmed text, or null when there is none.</summary>
    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
