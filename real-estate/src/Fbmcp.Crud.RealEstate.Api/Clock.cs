// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api;

internal static class Clock
{
    public static DateOnly Today(this TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    /// <summary>What a clock on the wall of a house shows.</summary>
    /// <param name="zone">The house's time zone; null, or one that is not known: UTC.</param>
    public static DateTime At(this TimeProvider time, string? zone) =>
        TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone is not null && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out TimeZoneInfo? z) ? z : TimeZoneInfo.Utc).DateTime;

    /// <summary>The day it is at a house.</summary>
    public static DateOnly TodayAt(this TimeProvider time, string? zone) => DateOnly.FromDateTime(time.At(zone));
}
