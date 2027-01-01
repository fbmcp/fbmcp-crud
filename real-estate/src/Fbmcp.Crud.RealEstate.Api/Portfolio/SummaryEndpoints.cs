// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The portfolio figures and one house's figures. daph charts these; it never adds rows up itself.</summary>
internal static class SummaryEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/summary", Portfolio).WithTags("Summary").WithName("getPortfolioSummary");
        api.MapGet("/houses/{id:guid}/summary", OneHouse).WithTags("Summary").WithName("getHouseSummary");
    }

    /// <summary>All of the user's active houses. Archived houses are left out.</summary>
    /// <param name="currency">The currency of the money figures; absent: the one with the most houses.</param>
    private static async Task<Ok<PortfolioSummary>> Portfolio(string? currency, ClaimsPrincipal user, SummaryService summaries, CancellationToken ct) =>
        TypedResults.Ok(await summaries.PortfolioAsync(user.Caller(), currency, ct));

    /// <summary>One house, archived or not.</summary>
    private static async Task<Results<Ok<PortfolioSummary>, NotFound>> OneHouse(
        Guid id, ClaimsPrincipal user, SummaryService summaries, CancellationToken ct) =>
        (await summaries.HouseAsync(user.Caller(), id, ct)).Ok();
}
