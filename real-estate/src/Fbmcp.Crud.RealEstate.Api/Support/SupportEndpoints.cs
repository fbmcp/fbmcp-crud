// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of owners who let the support look, and those of the support.</summary>
internal static class SupportEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder owner = api.MapGroup("/support/visits").WithTags("Support");
        owner.MapGet("", List).WithName("listSupportVisits");
        owner.MapPost("", Allow).WithName("allowSupport");
        owner.MapDelete("/{id:guid}", End).WithName("endSupportVisit");
        RouteGroupBuilder desk = api.MapGroup("/support/desk").WithTags("Support");
        desk.MapGet("", Visits).WithName("listOpenSupportVisits");
        desk.MapPost("", Open).WithName("openSupportVisit");
        desk.MapGet("/{visit:guid}/houses/{house:guid}", House).WithName("getSupportHouse");
    }

    /// <summary>When the user let the support look, and each time they did.</summary>
    private static async Task<Ok<List<SupportVisitDto>>> List(ClaimsPrincipal user, SupportService support, CancellationToken ct) =>
        TypedResults.Ok(await support.ListAsync(user.Caller(), ct));

    /// <summary>Lets one person of the support look at some houses for a short time. Needs a recent sign-in.</summary>
    private static async Task<Results<Ok<SupportAllowedDto>, ValidationProblem, NotFound, Conflict<string>>> Allow(
        AllowSupportInput body, ClaimsPrincipal user, SupportService support, CancellationToken ct) => (await support.AllowAsync(user.Caller(), body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound>> End(Guid id, ClaimsPrincipal user, SupportService support, CancellationToken ct) =>
        (await support.EndAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>Support only: the visits that the user may make now.</summary>
    private static async Task<Ok<List<OpenVisitDto>>> Visits(SupportDesk desk, CancellationToken ct) => TypedResults.Ok(await desk.ListAsync(ct));

    /// <summary>Support only: uses the code that an owner told. From then on nobody else can.</summary>
    private static async Task<Results<Ok<OpenVisitDto>, NotFound>> Open(SupportCodeInput body, ClaimsPrincipal user, SupportDesk desk, CancellationToken ct) =>
        (await desk.OpenAsync(user.Caller(), body, ct)).Ok();

    /// <summary>Support only: a house of a visit. Its owner sees that it was looked at.</summary>
    private static async Task<Results<Ok<SupportHouseDto>, NotFound>> House(Guid visit, Guid house, ClaimsPrincipal user, SupportDesk desk, CancellationToken ct) =>
        (await desk.HouseAsync(user.Caller(), visit, house, ct)).Ok();
}
