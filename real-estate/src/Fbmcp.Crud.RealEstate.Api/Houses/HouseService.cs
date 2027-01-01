// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Leaving;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>A user's houses. Another user's house is 404, never 403, so its existence never shows.</summary>
internal sealed class HouseService(RealEstateDbContext db, HouseAccess access, IOwnAccount account, TimeProvider time)
{
    /// <summary>How many houses one user may hold, archived ones included.</summary>
    public const int MaxPerOwner = 500;

    public async Task<List<HouseDto>> ListAsync(Caller caller, bool? archived, CancellationToken ct)
    {
        IQueryable<House> q = access.Houses(caller, HouseAction.ReadHouse).AsNoTracking();
        if (archived is { } a)
        {
            q = q.Where(p => p.Archived == a);
        }
        List<House> rows = await q.OrderBy(p => p.Name).ThenBy(p => p.CreatedAt).ToListAsync(ct);
        Dictionary<string, bool> together = await db.OwnershipsAsync(caller, ct);
        return rows.Select(p => p.Dto(caller, together)).ToList();
    }

    public async Task<Outcome<HouseDto>> GetAsync(Caller caller, Guid id, CancellationToken ct) =>
        await access.FindAsync(caller, id, HouseAction.ReadHouse, ct) is { } p ? p.Dto(caller, await db.OwnershipsAsync(caller, ct)) : Outcome.Missing;

    public async Task<Outcome<HouseDto>> CreateAsync(Caller caller, HouseInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await db.Houses.OwnedBy(caller.Id).CountAsync(ct) >= MaxPerOwner)
        {
            return Outcome.Refused($"At most {MaxPerOwner} houses per user.");
        }
        // First, so that nobody has a house and not the rights of an owner.
        await account.BecomeOwnerAsync(ct);
        DateTimeOffset now = time.GetUtcNow();
        var p = new House { Id = Guid.CreateVersion7(), OwnerId = caller.Id, CreatedAt = now };
        Apply(p, body, now);
        db.Houses.Add(p);
        await db.SaveChangesAsync(ct);
        return p.Dto(caller, []);
    }

    public async Task<Outcome<HouseDto>> UpdateAsync(Caller caller, Guid id, HouseInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(id, ct);
        if (await access.FindAsync(caller, id, HouseAction.ChangeHouse, ct) is not { } p)
        {
            return Outcome.Missing;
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
                return checks;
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
        return p.Dto(caller, await db.OwnershipsAsync(caller, ct));
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid id, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(id, ct);
        if (!await access.MayAsync(caller, id, HouseAction.DeleteHouse, ct))
        {
            return await access.MayAsync(caller, id, HouseAction.ReadHouse, ct)
                ? Outcome.Refused("You own this house with others. Only the one who manages it can delete it.")
                : Outcome.Missing;
        }
        if (await db.Channels.AnyAsync(c => c.HouseId == id && (c.State == ChannelLinkState.Open || db.ChannelChanges.Any(x => x.HouseId == id)), ct))
        {
            return Outcome.Refused("The booking platforms can still sell this house. Take it off them first, and wait until they know.");
        }
        await db.LockPeopleOf(id, ct);
        List<Guid> people = await db.Bookings.Where(b => b.HouseId == id).Select(b => b.PersonId)
            .Union(db.Tenancies.Where(t => t.HouseId == id).Select(t => t.PersonId)).ToListAsync(ct);
        await access.Houses(caller, HouseAction.DeleteHouse).Where(p => p.Id == id).ExecuteDeleteAsync(ct);
        await db.ForgetAsync(people, ct);
        // Its conversations are kept by another service, which learns it from here.
        await db.MessageThreads.Where(t => t.HouseId == id).EndAsync(ct);
        await tx.CommitAsync(ct);
        return Outcome.Done;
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
        .Range("minNights", i.MinNights, 1, BookingService.MaxNights)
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
