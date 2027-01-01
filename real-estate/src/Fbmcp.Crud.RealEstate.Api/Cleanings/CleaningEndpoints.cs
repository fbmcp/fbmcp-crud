// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of the cleanings of an owner's houses.</summary>
internal static class CleaningEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/cleanings").WithTags("Cleanings");
        g.MapGet("", List).WithName("listCleanings");
        g.MapPut("/{id:guid}/done", SetDone).WithName("setCleaningDone");
    }

    /// <summary>The cleanings of a period at all houses that have someone who cleans.</summary>
    /// <param name="from">The first day.</param>
    /// <param name="to">The day after the last; at most 100 days later.</param>
    private static async Task<Results<Ok<List<CleaningDto>>, ValidationProblem>> List(DateOnly from, DateOnly to, ClaimsPrincipal user, CleaningService cleanings, CancellationToken ct) =>
        (await cleanings.ListAsync(user.Caller(), from, to, ct)).Ok();

    private static async Task<Results<Ok<CleaningDto>, NotFound, Conflict<string>>> SetDone(Guid id, DoneInput body, ClaimsPrincipal user, CleaningService cleanings, CancellationToken ct) =>
        (await cleanings.SetDoneAsync(user.Caller(), id, body, ct)).Ok();
}
