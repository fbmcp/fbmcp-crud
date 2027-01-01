// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>Which cleanings follow from the stays of one house, and what the cleaner hears. No database.</summary>
public sealed class CleaningPlanTests
{
    private static readonly Guid House = Guid.NewGuid(), A = Guid.NewGuid(), B = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 9, 0, 0, TimeSpan.Zero);

    private static DateOnly Day(int day) => new(2026, 3, day);

    private static Staying Stay(Guid id, int from, int? to) => new(id, Day(from), to is { } t ? Day(t) : null);

    private readonly List<Cleaning> _there = [];

    private List<(NoticeKind Kind, DateOnly Day, DateOnly? Before)> Compare(int today, params Staying[] stays)
    {
        List<CleaningChange> changes = CleaningPlan.Compare(House, stays, _there, Day(today), Now);
        _there.AddRange(changes.Select(c => c.Cleaning).Where(c => !_there.Contains(c)));
        return [.. changes.Select(c => (c.Kind, c.Cleaning.LeavesOn, c.Before))];
    }

    [Fact]
    public void Each_check_out_from_today_on_gets_one_cleaning()
    {
        Assert.Equal([(NoticeKind.New, Day(15), null), (NoticeKind.New, Day(20), null)], Compare(15, Stay(B, 15, 20), Stay(A, 10, 15)));
        Assert.Equal((Day(10), Day(15), true), (_there[0].ArrivesOn, _there[0].NextArrival!.Value, _there[0].IsUrgent()));
        Assert.Equal((null, false), (_there[1].NextArrival, _there[1].IsUrgent()));
        Assert.Empty(Compare(15, Stay(A, 10, 15), Stay(B, 15, 20)));
    }

    [Fact]
    public void A_stay_that_ended_before_and_a_tenancy_without_an_end_need_none() => Assert.Empty(Compare(15, Stay(A, 10, 14), Stay(B, 14, null)));

    [Fact]
    public void A_stay_that_moves_moves_its_cleaning()
    {
        Compare(15, Stay(A, 16, 18));
        Assert.Equal([(NoticeKind.Moved, Day(19), Day(18))], Compare(15, Stay(A, 16, 19)));
        // Only the arrival moved: the day to clean is the same.
        Assert.Empty(Compare(15, Stay(A, 17, 19)));
        Assert.Equal(Day(17), _there.Single().ArrivesOn);
    }

    [Fact]
    public void A_guest_on_the_same_day_makes_it_urgent_once()
    {
        Compare(15, Stay(A, 16, 18));
        Assert.Equal([(NoticeKind.Urgent, Day(18), null), (NoticeKind.New, Day(20), null)], Compare(15, Stay(A, 16, 18), Stay(B, 18, 20)));
        Assert.Empty(Compare(15, Stay(A, 16, 18), Stay(B, 18, 20)));
    }

    [Fact]
    public void A_cancelled_stay_cancels_it_and_can_come_back()
    {
        Compare(15, Stay(A, 16, 18));
        Assert.Equal([(NoticeKind.Cancelled, Day(18), null)], Compare(15));
        Assert.Empty(Compare(15));
        Assert.Equal([(NoticeKind.New, Day(18), null)], Compare(15, Stay(A, 16, 18)));
        Assert.Equal(CleaningState.Planned, _there.Single().State);
    }

    [Fact]
    public void What_is_done_stays_done_unless_the_guest_stays_longer()
    {
        Compare(15, Stay(A, 10, 15));
        Cleaning c = _there.Single();
        (c.State, c.DoneAt, c.DoneBy) = (CleaningState.Done, Now, "someone");
        Assert.Empty(Compare(15, Stay(A, 10, 15)));
        Assert.Empty(Compare(15));
        Assert.Equal(CleaningState.Done, c.State);
        // Cleaned after an early departure, which was entered afterwards.
        Assert.Empty(Compare(15, Stay(A, 10, 14)));
        Assert.Equal(CleaningState.Done, c.State);
        Assert.Equal([(NoticeKind.Moved, Day(17), Day(14))], Compare(15, Stay(A, 10, 17)));
        Assert.Equal((CleaningState.Planned, null), (c.State, c.DoneBy));
    }

    [Fact]
    public void A_late_one_stays_until_it_is_done_and_tells_nothing_new()
    {
        Compare(15, Stay(A, 10, 15));
        Assert.Empty(Compare(17, Stay(A, 10, 15), Stay(B, 15, null)));
        Assert.Equal(CleaningState.Planned, _there.Single().State);
        Assert.Empty(Compare(17));
        Assert.Equal(CleaningState.Cancelled, _there.Single().State);
    }
}
