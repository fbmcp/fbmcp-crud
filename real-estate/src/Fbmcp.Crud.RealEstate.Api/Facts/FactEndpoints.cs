// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of what guests should know about a house.</summary>
internal static class FactEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/facts").WithTags("Facts");
        g.MapGet("", List).WithName("listFacts");
        g.MapPost("", Create).WithName("createFact");
        g.MapPut("/{id:guid}", Update).WithName("updateFact");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteFact");
    }

    private static async Task<Results<Ok<HouseFacts>, NotFound>> List(Guid houseId, ClaimsPrincipal user, FactService facts, CancellationToken ct) =>
        (await facts.ListAsync(user.Caller(), houseId, ct)).Ok();

    /// <summary>Adds an entry. 409 when the house's entries would be too long together.</summary>
    private static async Task<Results<Created<FactDto>, ValidationProblem, NotFound, Conflict<string>>> Create(
        Guid houseId, FactInput body, ClaimsPrincipal user, FactService facts, CancellationToken ct) =>
        (await facts.CreateAsync(user.Caller(), houseId, body, ct)).Created(f => $"/api/v1/houses/{houseId}/facts/{f.Id}");

    /// <summary>Replaces an entry. 409 when the house's entries would be too long together.</summary>
    private static async Task<Results<Ok<FactDto>, ValidationProblem, NotFound, Conflict<string>>> Update(
        Guid houseId, Guid id, FactInput body, ClaimsPrincipal user, FactService facts, CancellationToken ct) =>
        (await facts.UpdateAsync(user.Caller(), houseId, id, body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound>> Delete(Guid houseId, Guid id, ClaimsPrincipal user, FactService facts, CancellationToken ct) =>
        (await facts.DeleteAsync(user.Caller(), houseId, id, ct)).NoContent();
}
