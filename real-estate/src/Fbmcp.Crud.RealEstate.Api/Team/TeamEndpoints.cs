// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of the people who help an owner.</summary>
internal static class TeamEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/team").WithTags("Team");
        g.MapGet("", Get).WithName("getTeam");
        g.MapPut("/people/{id:guid}", Update).WithName("updateTeamPerson");
        g.MapDelete("/people/{id:guid}", Remove).WithName("removeTeamPerson");
        g.MapDelete("/co-owners/{id:guid}", RemoveOwner).WithName("removeCoOwner");
        g.MapPost("/invitations", Invite).WithName("inviteToTeam");
        g.MapDelete("/invitations/{id:guid}", Cancel).WithName("cancelInvitation");
        g.MapPost("/invitations/accept", Accept).WithName("acceptInvitation");
        g.MapGet("/code-views", CodeViews).WithName("listCodeViews");
    }

    private static async Task<Ok<TeamDto>> Get(ClaimsPrincipal user, TeamService team, CancellationToken ct) => TypedResults.Ok(await team.GetAsync(user.Caller(), ct));

    /// <summary>Replaces what someone may do, at all of the owner's houses. Needs a recent sign-in.</summary>
    private static async Task<Results<Ok<TeamPersonDto>, ValidationProblem, NotFound>> Update(
        Guid id, TeamPersonInput body, ClaimsPrincipal user, TeamService team, CancellationToken ct) =>
        (await team.UpdateAsync(user.Caller(), id, body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound>> Remove(Guid id, ClaimsPrincipal user, TeamService team, CancellationToken ct) =>
        (await team.RemoveAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>
    /// Takes the houses that the user owns with others from one of the owners, who may be the user. Needs a recent sign-in. 409:
    /// another one manages the houses, or nobody would own them.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> RemoveOwner(Guid id, ClaimsPrincipal user, CoOwnerService owners, CancellationToken ct) =>
        (await owners.RemoveAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>Sends an invitation by email. Needs a recent sign-in. 409 when it cannot be sent to this address now.</summary>
    private static async Task<Results<Ok<InvitationDto>, ValidationProblem, NotFound, Conflict<string>, ProblemHttpResult>> Invite(
        InvitationInput body, ClaimsPrincipal user, InvitationService invitations, CancellationToken ct) =>
        (await invitations.InviteAsync(user.Caller(), body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound>> Cancel(Guid id, ClaimsPrincipal user, InvitationService invitations, CancellationToken ct) =>
        (await invitations.CancelAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>Accepts an invitation. 404: there is none with this secret, or it was used, taken back or is too old.</summary>
    private static async Task<Results<Ok<AcceptedDto>, NotFound, Conflict<string>>> Accept(
        AcceptInput body, ClaimsPrincipal user, InvitationService invitations, CancellationToken ct) =>
        (await invitations.AcceptAsync(user.Caller(), body, ct)).Ok();

    /// <summary>Who looked at which door code, the latest first.</summary>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<CodeViewDto>>, ValidationProblem>> CodeViews(
        int? page, int? pageSize, ClaimsPrincipal user, TeamService team, CancellationToken ct) =>
        (await team.CodeViewsAsync(user.Caller(), page, pageSize, ct)).Ok();
}
