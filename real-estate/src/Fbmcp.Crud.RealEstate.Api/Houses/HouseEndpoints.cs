// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of a user's houses.</summary>
internal static class HouseEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses").WithTags("Houses");
        g.MapGet("", List).WithName("listHouses");
        g.MapPost("", Create).WithName("createHouse");
        g.MapGet("/{id:guid}", Get).WithName("getHouse");
        g.MapPut("/{id:guid}", Update).WithName("updateHouse");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteHouse");
    }

    /// <param name="archived">True: only archived houses; false: only active ones; absent: all.</param>
    private static async Task<Ok<List<HouseDto>>> List(bool? archived, ClaimsPrincipal user, HouseService houses, CancellationToken ct) =>
        TypedResults.Ok(await houses.ListAsync(user.Caller(), archived, ct));

    private static async Task<Results<Ok<HouseDto>, NotFound>> Get(Guid id, ClaimsPrincipal user, HouseService houses, CancellationToken ct) =>
        (await houses.GetAsync(user.Caller(), id, ct)).Ok();

    private static async Task<Results<Created<HouseDto>, ValidationProblem, Conflict<string>>> Create(
        HouseInput body, ClaimsPrincipal user, HouseService houses, CancellationToken ct) =>
        (await houses.CreateAsync(user.Caller(), body, ct)).Created(p => $"/api/v1/houses/{p.Id}");

    private static async Task<Results<Ok<HouseDto>, ValidationProblem, NotFound>> Update(
        Guid id, HouseInput body, ClaimsPrincipal user, HouseService houses, CancellationToken ct) =>
        (await houses.UpdateAsync(user.Caller(), id, body, ct)).Ok();

    /// <summary>Deletes the house with its bookings, tenancies, prices, maintenance, ledger and facts, and the guests and tenants who stayed in no other house. Archive it to keep its history.
    /// A house that the platforms still sell is taken off them first: 409.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> Delete(
        Guid id, ClaimsPrincipal user, HouseService houses, CancellationToken ct) =>
        (await houses.DeleteAsync(user.Caller(), id, ct)).NoContent();
}
