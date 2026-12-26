// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>All of a user's houses in one calendar.</summary>
internal static class CalendarEndpoints
{
    public const int MaxDays = 100;

    public static void Map(RouteGroupBuilder api) =>
        api.MapGet("/calendar", Get).WithTags("Summary").WithName("getCalendar");

    /// <summary>Who holds the nights of each active house. The last day is not included; at most 100 days.</summary>
    private static async Task<Results<Ok<IReadOnlyList<CalendarHouseDto>>, ValidationProblem>> Get(
        DateOnly from, DateOnly to, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        var checks = new Checks();
        checks.That(to > from && to.DayNumber - from.DayNumber <= MaxDays, "to", $"Ask for 1 to {MaxDays} days.");
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        string owner = user.OwnerId();
        var houses = await db.Houses.AsNoTracking().Where(h => h.OwnerId == owner && !h.Archived)
            .OrderBy(h => h.Name).ThenBy(h => h.Id).Select(h => new { h.Id, h.Name, h.RentalMode }).ToListAsync(ct);
        List<Guid> ids = [.. houses.Select(h => h.Id)];
        List<Booking> bookings = await db.Bookings.AsNoTracking()
            .Where(b => ids.Contains(b.HouseId) && b.Status != BookingStatus.Cancelled && b.CheckIn < to && b.CheckOut > from).ToListAsync(ct);
        HashSet<Guid> twice = [.. await db.DoubleBookings()
            .Where(b => ids.Contains(b.HouseId) && b.CheckIn < to && b.CheckOut > from).Select(b => b.Id).ToListAsync(ct)];
        List<Tenancy> lets = await db.Tenancies.AsNoTracking()
            .Where(t => ids.Contains(t.HouseId) && t.StartsOn < to && (t.EndsOn == null || t.EndsOn > from)).ToListAsync(ct);
        ILookup<Guid, CalendarStayDto> stays = bookings
            .Select(b => (b.HouseId, Stay: new CalendarStayDto(b.Id, StayKind.Booking, b.GuestName, b.CheckIn, b.CheckOut,
                b.Status == BookingStatus.Tentative, b.Channel, b.Source, twice.Contains(b.Id))))
            .Concat(lets.Select(t => (t.HouseId, Stay: new CalendarStayDto(t.Id, StayKind.Tenancy, t.TenantName, t.StartsOn, t.EndsOn, false, null, null, false))))
            .OrderBy(x => x.Stay.From).ThenBy(x => x.Stay.Id).ToLookup(x => x.HouseId, x => x.Stay);
        return TypedResults.Ok<IReadOnlyList<CalendarHouseDto>>([.. houses.Select(h => new CalendarHouseDto(h.Id, h.Name, h.RentalMode, [.. stays[h.Id]]))]);
    }
}
