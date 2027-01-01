// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>When someone stays at a house. <paramref name="To"/> null: no end is agreed.</summary>
internal readonly record struct Staying(Guid Id, DateOnly From, DateOnly? To);

/// <summary>What the cleaner of a house hears of.</summary>
internal readonly record struct CleaningChange(Cleaning Cleaning, NoticeKind Kind, DateOnly? Before = null);

/// <summary>
/// Compares the cleanings of one house with its stays: each day on which a guest leaves needs one. It only reads and
/// changes what it is given, and is told the day.
/// </summary>
internal static class CleaningPlan
{
    /// <param name="stays">Those that count: confirmed, and ending today or later, or with a cleaning in <paramref name="cleanings"/>.</param>
    /// <param name="cleanings">Those that are planned, and those of today and later.</param>
    /// <param name="today">The day it is at the house.</param>
    /// <returns>What changed. New cleanings are in it and in no other place.</returns>
    public static List<CleaningChange> Compare(Guid house, IReadOnlyCollection<Staying> stays, IReadOnlyCollection<Cleaning> cleanings, DateOnly today, DateTimeOffset now)
    {
        var changes = new List<CleaningChange>();
        var known = cleanings.ToDictionary(c => c.StayId);
        foreach (Staying s in stays.Where(s => s.To is not null).OrderBy(s => s.To).ThenBy(s => s.Id))
        {
            DateOnly leaves = s.To!.Value;
            DateOnly? next = stays.Where(o => o.Id != s.Id && o.From >= leaves).Select(o => (DateOnly?)o.From).Min();
            if (!known.Remove(s.Id, out Cleaning? c))
            {
                if (leaves >= today)
                {
                    c = new Cleaning { Id = Guid.CreateVersion7(), HouseId = house, StayId = s.Id, ArrivesOn = s.From, LeavesOn = leaves, NextArrival = next, UpdatedAt = now };
                    changes.Add(new CleaningChange(c, NoticeKind.New));
                }
                continue;
            }
            (DateOnly before, bool wasUrgent) = (c.LeavesOn, c.IsUrgent());
            if ((c.ArrivesOn, c.LeavesOn, c.NextArrival) != (s.From, leaves, next))
            {
                (c.ArrivesOn, c.LeavesOn, c.NextArrival, c.UpdatedAt) = (s.From, leaves, next, now);
            }
            if (c.State == CleaningState.Cancelled)
            {
                Plan(c, now);
                if (leaves >= today)
                {
                    changes.Add(new CleaningChange(c, NoticeKind.New));
                }
            }
            else if (leaves != before && (c.State == CleaningState.Planned || leaves > before))
            {
                // A guest who stays longer after all leaves the house to clean again.
                Plan(c, now);
                changes.Add(new CleaningChange(c, NoticeKind.Moved, before));
            }
            else if (c.State == CleaningState.Planned && c.IsUrgent() && !wasUrgent && leaves >= today)
            {
                changes.Add(new CleaningChange(c, NoticeKind.Urgent));
            }
        }
        foreach (Cleaning c in known.Values.Where(c => c.State == CleaningState.Planned).OrderBy(c => c.LeavesOn))
        {
            (c.State, c.UpdatedAt) = (CleaningState.Cancelled, now);
            if (c.LeavesOn >= today)
            {
                changes.Add(new CleaningChange(c, NoticeKind.Cancelled));
            }
        }
        return changes;
    }

    /// <summary>The next guest comes on the same day.</summary>
    public static bool IsUrgent(this Cleaning c) => c.NextArrival == c.LeavesOn;

    private static void Plan(Cleaning c, DateTimeOffset now) => (c.State, c.DoneAt, c.DoneBy, c.UpdatedAt) = (CleaningState.Planned, null, null, now);
}
