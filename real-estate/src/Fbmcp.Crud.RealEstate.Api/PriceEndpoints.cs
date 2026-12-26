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

/// <summary>What each night of a house costs, and its shortest stay. Only the nights that differ from the house's usual are kept.</summary>
internal static class PriceEndpoints
{
    /// <summary>The most nights read or set at once: two years.</summary>
    public const int MaxRange = 731;

    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/prices").WithTags("Prices");
        g.MapGet("", List).WithName("listPrices");
        g.MapPut("", Set).WithName("setPrices");
    }

    /// <summary>Every night of the range, with the price that holds.</summary>
    /// <param name="from">The first night.</param>
    /// <param name="to">The last night, included.</param>
    private static async Task<Results<Ok<List<NightDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, DateOnly from, DateOnly to, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        Checks checks = CheckRange(from, to);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (await db.Owned(user, houseId, ct) is not { } h)
        {
            return TypedResults.NotFound();
        }
        return TypedResults.Ok(await Read(db, h, from, to, ct));
    }

    /// <summary>Sets the nights of a range. What is left out stays as it is, unless <c>reset</c> is true.</summary>
    private static async Task<Results<Ok<List<NightDto>>, ValidationProblem, NotFound>> Set(
        Guid houseId, PricesInput body, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        Checks checks = CheckRange(body.From, body.To)
            .Defined("nights", body.Nights)
            .Range("price", body.Price, 0m, 1_000_000m)
            .Range("minNights", body.MinNights, 1, BookingEndpoints.MaxNights)
            .That(body.Reset || body.Price is not null || body.MinNights is not null, "price", "Give a price, a shortest stay or both.");
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (await db.Owned(user, houseId, ct) is not { } h)
        {
            return TypedResults.NotFound();
        }
        List<DateOnly> nights = [.. Days(body.From, body.To).Where(d => Matches(d, body.Nights))];
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (body.Reset)
        {
            await db.Prices.Where(p => p.HouseId == houseId && nights.Contains(p.Night)).ExecuteDeleteAsync(ct);
        }
        if (body.Price is not null || body.MinNights is not null)
        {
            Dictionary<DateOnly, NightPrice> own = await db.Prices
                .Where(p => p.HouseId == houseId && nights.Contains(p.Night))
                .ToDictionaryAsync(p => p.Night, ct);
            foreach (DateOnly d in nights)
            {
                if (!own.TryGetValue(d, out NightPrice? p))
                {
                    p = new NightPrice { HouseId = houseId, Night = d };
                    db.Prices.Add(p);
                }
                p.Price = body.Price ?? p.Price;
                p.MinNights = body.MinNights ?? p.MinNights;
            }
        }
        await db.QueuePrices(houseId, body.From, body.To.AddDays(1), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(await Read(db, h, body.From, body.To, ct));
    }

    private static async Task<List<NightDto>> Read(RealEstateDbContext db, House h, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Dictionary<DateOnly, NightPrice> own = await db.Prices.AsNoTracking()
            .Where(p => p.HouseId == h.Id && p.Night >= from && p.Night <= to)
            .ToDictionaryAsync(p => p.Night, ct);
        return [.. Days(from, to).Select(d =>
        {
            NightPrice? p = own.GetValueOrDefault(d);
            return new NightDto(d, p?.Price ?? h.NightlyRate, p?.MinNights ?? h.MinNights ?? 1, p is not null);
        })];
    }

    private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to) =>
        Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays);

    private static bool Matches(DateOnly d, NightsOfWeek nights)
    {
        bool weekend = d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;
        return nights == NightsOfWeek.All || weekend == (nights == NightsOfWeek.Weekend);
    }

    private static Checks CheckRange(DateOnly from, DateOnly to) => new Checks()
        .That(to >= from, "to", "Must not be before the first night.")
        .That(to.DayNumber - from.DayNumber < MaxRange, "to", $"At most {MaxRange} nights at once.");
}
