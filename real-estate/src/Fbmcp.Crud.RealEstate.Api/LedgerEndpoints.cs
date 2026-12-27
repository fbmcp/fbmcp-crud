// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>Money in and out of one house, besides its bookings: rent, mortgage, tax, insurance, bills.</summary>
internal static class LedgerEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/ledger").WithTags("Ledger");
        g.MapGet("", List).WithName("listLedger");
        g.MapPost("", Create).WithName("createLedgerEntry");
        g.MapPut("/{id:guid}", Update).WithName("updateLedgerEntry");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteLedgerEntry");
    }

    /// <summary>A house's income and costs, the newest first. Bookings are not in it.</summary>
    /// <param name="from">From this day, included.</param>
    /// <param name="to">Before this day.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<LedgerDto>>, ValidationProblem, NotFound>> List(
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
        IQueryable<LedgerEntry> q = db.Ledger.AsNoTracking().Where(e => e.HouseId == houseId);
        if (from is { } f)
        {
            q = q.Where(e => e.Date >= f);
        }
        if (to is { } t)
        {
            q = q.Where(e => e.Date < t);
        }
        (List<LedgerEntry> rows, int total) = await q.OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id)
            .PageAsync(page, pageSize, ct);
        return TypedResults.Ok(new PageOf<LedgerDto>([.. rows.Select(e => e.Dto())], total));
    }

    private static async Task<Results<Created<LedgerDto>, ValidationProblem, NotFound>> Create(
        Guid houseId, LedgerInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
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
        DateTimeOffset now = time.GetUtcNow();
        var e = new LedgerEntry { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(e, body, now);
        db.Ledger.Add(e);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/houses/{houseId}/ledger/{e.Id}", e.Dto());
    }

    private static async Task<Results<Ok<LedgerDto>, ValidationProblem, NotFound>> Update(
        Guid houseId, Guid id, LedgerInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct)
            || await db.Ledger.FirstOrDefaultAsync(e => e.Id == id && e.HouseId == houseId, ct) is not { } e)
        {
            return TypedResults.NotFound();
        }
        Apply(e, body, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(e.Dto());
    }

    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        int n = await db.Ledger.Where(e => e.Id == id && e.HouseId == houseId).ExecuteDeleteAsync(ct);
        return n == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static Checks Check(LedgerInput i) => new Checks()
        .Defined("kind", i.Kind)
        .Defined("category", i.Category)
        .Range("amount", i.Amount, 0m, 100_000_000m)
        .MaxLength("description", i.Description, 400);

    private static void Apply(LedgerEntry e, LedgerInput i, DateTimeOffset now)
    {
        e.Date = i.Date;
        e.Kind = i.Kind;
        e.Category = i.Category;
        e.Amount = i.Amount;
        e.Description = string.IsNullOrWhiteSpace(i.Description) ? null : i.Description.Trim();
        e.UpdatedAt = now;
    }
}
