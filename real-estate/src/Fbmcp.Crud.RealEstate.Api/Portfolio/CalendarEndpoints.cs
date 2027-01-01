// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The route of the calendar of all houses.</summary>
internal static class CalendarEndpoints
{
    public static void Map(RouteGroupBuilder api) =>
        api.MapGet("/calendar", Get).WithTags("Summary").WithName("getCalendar");

    /// <summary>Who holds the nights of each active house. The last day is not included; at most 100 days.</summary>
    private static async Task<Results<Ok<List<CalendarHouseDto>>, ValidationProblem>> Get(
        DateOnly from, DateOnly to, ClaimsPrincipal user, CalendarService calendar, CancellationToken ct) =>
        (await calendar.GetAsync(user.Caller(), from, to, ct)).Ok();
}
