// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of the codes of a house. They are apart from the house's other routes, so that no assistant can read a code.</summary>
internal static class CodeEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/codes/{houseId:guid}").WithTags("Codes");
        g.MapGet("", List).WithName("listCodes");
        g.MapPost("", Create).WithName("createCode");
        g.MapPut("/{id:guid}", Update).WithName("updateCode");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteCode");
    }

    private static async Task<Results<Ok<List<CodeDto>>, NotFound>> List(Guid houseId, ClaimsPrincipal user, CodeService codes, CancellationToken ct) =>
        (await codes.ListAsync(user.Caller(), houseId, ct)).Ok();

    private static async Task<Results<Ok<CodeDto>, ValidationProblem, NotFound, Conflict<string>>> Create(
        Guid houseId, CodeInput body, ClaimsPrincipal user, CodeService codes, CancellationToken ct) =>
        (await codes.CreateAsync(user.Caller(), houseId, body, ct)).Ok();

    private static async Task<Results<Ok<CodeDto>, ValidationProblem, NotFound>> Update(
        Guid houseId, Guid id, CodeInput body, ClaimsPrincipal user, CodeService codes, CancellationToken ct) =>
        (await codes.UpdateAsync(user.Caller(), houseId, id, body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound>> Delete(Guid houseId, Guid id, ClaimsPrincipal user, CodeService codes, CancellationToken ct) =>
        (await codes.DeleteAsync(user.Caller(), houseId, id, ct)).NoContent();
}
