// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>Who holds a house's nights. Bookings and tenancies share one calendar, and a night has one holder.</summary>
internal static class HouseCalendar
{
    /// <summary>
    /// Opens a transaction that holds the house's calendar until it ends, so two saves at once cannot both find the
    /// same nights free.
    /// </summary>
    public static async Task<IDbContextTransaction> LockCalendar(this RealEstateDbContext db, Guid houseId, CancellationToken ct)
    {
        IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM houses WHERE id = {houseId} FOR NO KEY UPDATE", ct);
        return tx;
    }

    /// <summary>
    /// Which of <paramref name="rows"/> share a night with another booking or a tenancy. Only a platform can cause it:
    /// it had sold the night before it heard that the night was taken.
    /// </summary>
    public static async Task<HashSet<Guid>> DoubleBooked(
        this RealEstateDbContext db, Guid houseId, IReadOnlyCollection<Booking> rows, CancellationToken ct)
    {
        List<Booking> held = [.. rows.Where(b => b.Status != BookingStatus.Cancelled)];
        if (held.Count == 0)
        {
            return [];
        }
        DateOnly from = held.Min(b => b.CheckIn), to = held.Max(b => b.CheckOut);
        var stays = await db.Bookings.AsNoTracking()
            .Where(b => b.HouseId == houseId && b.Status != BookingStatus.Cancelled && b.CheckIn < to && b.CheckOut > from)
            .Select(b => new { b.Id, From = b.CheckIn, To = b.CheckOut }).ToListAsync(ct);
        var lets = await db.Tenancies.AsNoTracking()
            .Where(t => t.HouseId == houseId && t.StartsOn < to && (t.EndsOn == null || t.EndsOn > from))
            .Select(t => new { t.StartsOn, t.EndsOn }).ToListAsync(ct);
        return [.. held.Where(b => stays.Any(s => s.Id != b.Id && s.From < b.CheckOut && b.CheckIn < s.To)
                                   || lets.Any(t => t.StartsOn < b.CheckOut && (t.EndsOn is null || b.CheckIn < t.EndsOn)))
            .Select(b => b.Id)];
    }

    /// <summary>The bookings that share a night with another booking or a tenancy.</summary>
    public static IQueryable<Booking> DoubleBookings(this RealEstateDbContext db) =>
        db.Bookings.AsNoTracking().Where(b => b.Status != BookingStatus.Cancelled
            && (db.Bookings.Any(o => o.HouseId == b.HouseId && o.Id != b.Id && o.Status != BookingStatus.Cancelled && o.CheckIn < b.CheckOut && o.CheckOut > b.CheckIn)
                || db.Tenancies.Any(t => t.HouseId == b.HouseId && t.StartsOn < b.CheckOut && (t.EndsOn == null || t.EndsOn > b.CheckIn))));

    /// <summary>Why the nights are not free, or null. A cancelled booking holds none.</summary>
    /// <param name="self">The booking or tenancy being moved: it does not stand in its own way.</param>
    /// <param name="to">The day the stay ends; null: it has no end.</param>
    public static async Task<string?> Clash(
        this RealEstateDbContext db, Guid houseId, Guid? self, DateOnly from, DateOnly? to, CancellationToken ct)
    {
        DateOnly end = to ?? DateOnly.MaxValue;
        Booking? stay = await db.Bookings.AsNoTracking()
            .Where(b => b.HouseId == houseId && b.Id != self && b.Status != BookingStatus.Cancelled
                        && b.CheckIn < end && from < b.CheckOut)
            .OrderBy(b => b.CheckIn)
            .FirstOrDefaultAsync(ct);
        if (stay is not null)
        {
            return $"These nights overlap the booking of {stay.GuestName} ({stay.CheckIn:yyyy-MM-dd} to {stay.CheckOut:yyyy-MM-dd}).";
        }
        Tenancy? let = await db.Tenancies.AsNoTracking()
            .Where(t => t.HouseId == houseId && t.Id != self && t.StartsOn < end && (t.EndsOn == null || from < t.EndsOn))
            .OrderBy(t => t.StartsOn)
            .FirstOrDefaultAsync(ct);
        return let switch
        {
            null => null,
            { EndsOn: { } last } => $"These nights overlap the tenancy of {let.TenantName} ({let.StartsOn:yyyy-MM-dd} to {last:yyyy-MM-dd}).",
            _ => $"These nights overlap the tenancy of {let.TenantName}, from {let.StartsOn:yyyy-MM-dd} with no end.",
        };
    }
}
