// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <param name="LeavesOn">The day to clean.</param>
/// <param name="NextArrival">When the next guest comes; null: nobody is booked.</param>
/// <param name="Urgent">The next guest comes on the same day.</param>
/// <param name="Late">It should have been done on an earlier day.</param>
/// <param name="DoneBy">What the owner calls whoever did it; null: the owner, or someone who does not help any more.</param>
public sealed record CleaningDto(
    Guid Id, Guid HouseId, DateOnly ArrivesOn, DateOnly LeavesOn, DateOnly? NextArrival, CleaningState State, bool Urgent, bool Late, DateTimeOffset? DoneAt, string? DoneBy);

public sealed record DoneInput(bool Done);

/// <summary>The cleanings of an owner's houses.</summary>
internal sealed class CleaningService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    /// <summary>The cleanings of a period at all houses, the first day first.</summary>
    public async Task<Outcome<List<CleaningDto>>> ListAsync(Caller caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Checks checks = CheckPeriod(from, to);
        if (!checks.Ok)
        {
            return checks;
        }
        Dictionary<Guid, string?> houses = await access.Houses(caller, HouseAction.ReadCleanings).Where(h => !h.Archived).ToDictionaryAsync(h => h.Id, h => h.TimeZone, ct);
        List<Cleaning> rows = await db.Cleanings.AsNoTracking().Where(c => houses.Keys.Contains(c.HouseId) && c.LeavesOn >= from && c.LeavesOn < to)
            .OrderBy(c => c.LeavesOn).ThenBy(c => c.Id).ToListAsync(ct);
        Dictionary<string, string> names = await db.NamesAsync(caller, ct);
        return rows.Select(c => Dto(c, time.TodayAt(houses[c.HouseId]), names)).ToList();
    }

    public async Task<Outcome<CleaningDto>> SetDoneAsync(Caller caller, Guid id, DoneInput body, CancellationToken ct)
    {
        Cleaning? c = await db.Cleanings.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || await access.FindAsync(caller, c.HouseId, HouseAction.ChangeCleanings, ct) is not { } house)
        {
            return Outcome.Missing;
        }
        if (c.State == CleaningState.Cancelled)
        {
            return Outcome.Refused("This cleaning was cancelled.");
        }
        DateTimeOffset now = time.GetUtcNow();
        (c.State, c.DoneAt, c.DoneBy, c.UpdatedAt) = body.Done ? (CleaningState.Done, now, caller.Id, now) : (CleaningState.Planned, (DateTimeOffset?)null, (string?)null, now);
        await db.SaveChangesAsync(ct);
        return Dto(c, time.TodayAt(house.TimeZone), await db.NamesAsync(caller, ct));
    }

    public static Checks CheckPeriod(DateOnly from, DateOnly to) =>
        new Checks().That(to > from && to.DayNumber - from.DayNumber <= CalendarService.MaxDays, "to", $"Ask for 1 to {CalendarService.MaxDays} days.");

    private static CleaningDto Dto(Cleaning c, DateOnly today, Dictionary<string, string> names) => new(
        c.Id, c.HouseId, c.ArrivesOn, c.LeavesOn, c.NextArrival, c.State, c.IsUrgent(), c.State == CleaningState.Planned && c.LeavesOn < today, c.DoneAt,
        c.DoneBy is { } by ? names.GetValueOrDefault(by) : null);
}
