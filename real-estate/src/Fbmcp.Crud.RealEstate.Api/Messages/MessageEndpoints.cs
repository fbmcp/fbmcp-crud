// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api.Messages;

/// <summary>The routes that fbmcp-messages calls with the token of a signed-in owner.</summary>
internal static class MessageEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/message-threads").ExcludeFromDescription();
        g.MapGet("/status", (MessageService messages) => TypedResults.Ok(messages.Status())).WithName("getMessagesStatus");
        g.MapGet("/owners", Owners).WithName("getMessagesOwners");
        g.MapGet("/stays", Stays).WithName("getMessagesStays");
        g.MapPost("/check", Check).WithName("checkMessageThreads");
        g.MapPost("/{id}/messages", Write).WithName("writeThreadMessage");
        g.MapGet("/{id}/file", File).WithName("getThreadFile");
    }

    private static async Task<Results<Ok<List<ThreadStayDto>>, ValidationProblem>> Stays(
        string[]? id, Guid? bookingId, ClaimsPrincipal user, MessageService messages, CancellationToken ct) =>
        (await messages.StaysAsync(user.Caller(), id, bookingId, ct)).Ok();

    private static async Task<Ok<List<string>>> Owners(ClaimsPrincipal user, MessageService messages, CancellationToken ct) =>
        TypedResults.Ok(await messages.OwnersAsync(user.Caller(), ct));

    private static async Task<NoContent> Check(ClaimsPrincipal user, MessageService messages, CancellationToken ct)
    {
        await messages.CheckAsync(user.Caller(), ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<WriteResult>, ValidationProblem, NotFound>> Write(
        string id, WriteInput body, ClaimsPrincipal user, MessageService messages, CancellationToken ct) =>
        (await messages.WriteAsync(user.Caller(), id, body, ct)).Ok();

    private static async Task<IResult> File(
        string id, string? path, HttpContext http, ClaimsPrincipal user, MessageService messages, CancellationToken ct)
    {
        Outcome<ThreadFile> found = await messages.FileAsync(user.Caller(), id, path, ct);
        if (found.Value is not { } file)
        {
            return found.Failure == Failure.Unavailable
                ? Results.Problem(found.Reason, statusCode: StatusCodes.Status503ServiceUnavailable)
                : Results.NotFound();
        }
        http.Response.RegisterForDispose(file.Answer);
        if (file.TooBig)
        {
            return Results.Problem("The file is too big.", statusCode: StatusCodes.Status502BadGateway);
        }
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Stream(await file.Answer.Content.ReadAsStreamAsync(ct), file.Type);
    }
}
