// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The long lets of one house and their rent. A paid rent is one income entry in the ledger, so it counts once;
/// deleting that entry makes the rent unpaid again.
/// </summary>
internal static class TenancyEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/tenancies").WithTags("Tenancies");
        g.MapGet("", List).WithName("listTenancies");
        g.MapPost("", Create).WithName("createTenancy");
        g.MapPut("/{id:guid}", Update).WithName("updateTenancy");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteTenancy");
        g.MapPost("/{id:guid}/rents", PayRent).WithName("payRent");
    }

    /// <summary>The latest first.</summary>
    private static async Task<Results<Ok<List<TenancyDto>>, NotFound>> List(
        Guid houseId, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        List<Tenancy> rows = await db.Tenancies.AsNoTracking().Where(t => t.HouseId == houseId)
            .OrderByDescending(t => t.StartsOn).ToListAsync(ct);
        ILookup<Guid, LedgerEntry> paid = await db.PaidRents([houseId], ct);
        return TypedResults.Ok(rows.Select(t => Dto(t, paid[t.Id], time.Today())).ToList());
    }

    private static async Task<Results<Created<TenancyDto>, ValidationProblem, NotFound, Conflict<string>>> Create(
        Guid houseId, TenancyInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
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
        if (await db.Clash(houseId, null, body.StartsOn, body.EndsOn, ct) is { } clash)
        {
            return TypedResults.Conflict(clash);
        }
        DateTimeOffset now = time.GetUtcNow();
        var t = new Tenancy { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(t, body, now);
        db.Tenancies.Add(t);
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/v1/houses/{houseId}/tenancies/{t.Id}", Dto(t, [], time.Today()));
    }

    private static async Task<Results<Ok<TenancyDto>, ValidationProblem, NotFound, Conflict<string>>> Update(
        Guid houseId, Guid id, TenancyInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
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
        if (await db.Tenancies.FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return TypedResults.NotFound();
        }
        // Nights it already holds stay its own, also when a platform sold them too: its other details can change.
        bool more = body.StartsOn < t.StartsOn || (body.EndsOn ?? DateOnly.MaxValue) > (t.EndsOn ?? DateOnly.MaxValue);
        if (more && await db.Clash(houseId, id, body.StartsOn, body.EndsOn, ct) is { } clash)
        {
            return TypedResults.Conflict(clash);
        }
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        Apply(t, body, time.GetUtcNow());
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        await db.SaveChangesAsync(ct);
        ILookup<Guid, LedgerEntry> paid = await db.PaidRents([houseId], ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(Dto(t, paid[t.Id], time.Today()));
    }

    /// <summary>Deletes the tenancy. The rent that was paid stays in the ledger: the money came in.</summary>
    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Tenancies.FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return TypedResults.NotFound();
        }
        db.Tenancies.Remove(t);
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Marks one month's rent as paid: writes its income entry in the ledger.</summary>
    private static async Task<Results<Ok<TenancyDto>, ValidationProblem, NotFound, Conflict<string>>> PayRent(
        Guid houseId, Guid id, RentPaidInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = new Checks().Range("amount", body.Amount, 0m, 10_000_000m);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Tenancies.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return TypedResults.NotFound();
        }
        DateOnly today = time.Today();
        List<LedgerEntry> paid = [.. (await db.PaidRents([houseId], ct))[id]];
        RentDto? rent = Rents(t, paid, today).FirstOrDefault(r => r.DueOn == body.DueOn);
        if (rent is null)
        {
            return checks.Add("dueOn", "No rent of this tenancy is due on this day.").Problem();
        }
        if (rent.PaidOn is not null)
        {
            return TypedResults.Conflict("This rent is already paid.");
        }
        DateTimeOffset now = time.GetUtcNow();
        var entry = new LedgerEntry
        {
            Id = Guid.CreateVersion7(),
            HouseId = houseId,
            Date = body.PaidOn ?? today,
            Kind = LedgerKind.Income,
            Category = LedgerCategory.Rent,
            Amount = body.Amount ?? t.MonthlyRent,
            Description = $"Rent of {t.TenantName}, {body.DueOn.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}",
            TenancyId = id,
            RentMonth = MonthOf(body.DueOn),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Ledger.Add(entry);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(Dto(t, [.. paid, entry], today));
    }

    /// <summary>The rent entries of the houses' tenancies, by tenancy.</summary>
    public static async Task<ILookup<Guid, LedgerEntry>> PaidRents(this RealEstateDbContext db, List<Guid> houses, CancellationToken ct) =>
        (await db.Ledger.AsNoTracking().Where(e => houses.Contains(e.HouseId) && e.TenancyId != null).ToListAsync(ct))
        .ToLookup(e => e.TenancyId!.Value);

    /// <summary>
    /// The rents of a tenancy, oldest first, up to the first unpaid one after today. They start with the month the
    /// tenancy was entered here: rent from before that was not asked for here, so it is never called overdue.
    /// </summary>
    public static List<RentDto> Rents(Tenancy t, IEnumerable<LedgerEntry> paid, DateOnly today)
    {
        Dictionary<DateOnly, LedgerEntry> byMonth = paid.Where(e => e.RentMonth is not null).ToDictionary(e => e.RentMonth!.Value);
        DateOnly entered = DateOnly.FromDateTime(t.CreatedAt.UtcDateTime);
        List<RentDto> rents = [];
        for (DateOnly month = MonthOf(entered > t.StartsOn ? entered : t.StartsOn); ; month = month.AddMonths(1))
        {
            DateOnly due = month.AddDays(Math.Min(t.RentDay, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
            if (due < t.StartsOn)
            {
                continue;
            }
            if (due >= t.EndsOn)
            {
                return rents;
            }
            LedgerEntry? e = byMonth.GetValueOrDefault(month);
            rents.Add(new RentDto(due, e?.Amount ?? t.MonthlyRent, e?.Date, e is null && due < today));
            if (e is null && due > today)
            {
                return rents;
            }
        }
    }

    private static DateOnly MonthOf(DateOnly d) => new(d.Year, d.Month, 1);

    public static TenancyDto Dto(Tenancy t, IEnumerable<LedgerEntry> paid, DateOnly today) => new(
        t.Id, t.HouseId, t.TenantName, t.StartsOn, t.EndsOn, t.MonthlyRent, t.Deposit, t.RentDay, t.Notes,
        Rents(t, paid, today), t.CreatedAt, t.UpdatedAt);

    private static Checks Check(TenancyInput i) => new Checks()
        .Required("tenantName", i.TenantName, 200)
        .That(i.StartsOn.Year is >= 1900 and <= 2200, "startsOn", "Not a day a tenancy can start.")
        .That(i.EndsOn is null || i.EndsOn > i.StartsOn, "endsOn", "Must be after the day it starts.")
        .Range("monthlyRent", i.MonthlyRent, 0m, 10_000_000m)
        .Range("deposit", i.Deposit, 0m, 100_000_000m)
        .Range("rentDay", i.RentDay, 1, 31)
        .MaxLength("notes", i.Notes, 4000);

    private static void Apply(Tenancy t, TenancyInput i, DateTimeOffset now)
    {
        t.TenantName = i.TenantName.Trim();
        t.StartsOn = i.StartsOn;
        t.EndsOn = i.EndsOn;
        t.MonthlyRent = i.MonthlyRent;
        t.Deposit = i.Deposit;
        t.RentDay = i.RentDay;
        t.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;
        t.UpdatedAt = now;
    }
}
