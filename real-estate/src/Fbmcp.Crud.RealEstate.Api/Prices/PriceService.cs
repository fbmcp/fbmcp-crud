// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>What each night of a house costs, and its shortest stay. Only the nights that differ from the house's usual are kept.</summary>
internal sealed class PriceService(RealEstateDbContext db, HouseAccess access)
{
    /// <summary>The most nights read or set at once: two years.</summary>
    public const int MaxRange = 731;

    public async Task<Outcome<List<NightDto>>> ListAsync(Caller caller, Guid houseId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Checks checks = CheckRange(from, to);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await access.FindAsync(caller, houseId, HouseAction.ReadPrices, ct) is not { } h)
        {
            return Outcome.Missing;
        }
        return await Read(h, from, to, ct);
    }

    public async Task<Outcome<List<NightDto>>> SetAsync(Caller caller, Guid houseId, PricesInput body, CancellationToken ct)
    {
        Checks checks = CheckRange(body.From, body.To)
            .Defined("nights", body.Nights)
            .Range("price", body.Price, 0m, 1_000_000m)
            .Range("minNights", body.MinNights, 1, BookingService.MaxNights)
            .That(body.Reset || body.Price is not null || body.MinNights is not null, "price", "Give a price, a shortest stay or both.");
        if (!checks.Ok)
        {
            return checks;
        }
        if (await access.FindAsync(caller, houseId, HouseAction.ChangePrices, ct) is not { } h)
        {
            return Outcome.Missing;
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
        return await Read(h, body.From, body.To, ct);
    }

    private async Task<List<NightDto>> Read(House h, DateOnly from, DateOnly to, CancellationToken ct)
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
