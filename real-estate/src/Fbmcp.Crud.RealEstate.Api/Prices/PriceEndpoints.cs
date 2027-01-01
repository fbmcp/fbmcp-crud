// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of what a house's nights cost.</summary>
internal static class PriceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/prices").WithTags("Prices");
        g.MapGet("", List).WithName("listPrices");
        g.MapPut("", Set).WithName("setPrices");
    }

    /// <summary>Every night of the range, with the price that holds.</summary>
    /// <param name="from">The first night.</param>
    /// <param name="to">The last night, included.</param>
    private static async Task<Results<Ok<List<NightDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, DateOnly from, DateOnly to, ClaimsPrincipal user, PriceService prices, CancellationToken ct) =>
        (await prices.ListAsync(user.Caller(), houseId, from, to, ct)).Ok();

    /// <summary>Sets the nights of a range. What is left out stays as it is, unless <c>reset</c> is true.</summary>
    private static async Task<Results<Ok<List<NightDto>>, ValidationProblem, NotFound>> Set(
        Guid houseId, PricesInput body, ClaimsPrincipal user, PriceService prices, CancellationToken ct) =>
        (await prices.SetAsync(user.Caller(), houseId, body, ct)).Ok();
}
