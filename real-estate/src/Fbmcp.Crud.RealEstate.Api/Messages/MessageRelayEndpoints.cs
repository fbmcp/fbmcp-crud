// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api.Messages;

/// <summary>The routes that fbmcp-messages calls for itself. Its certificate is its sign-in, and with it nothing can be sent.</summary>
internal static class MessageRelayEndpoints
{
    public static void Map(WebApplication app)
    {
        // Also while messages are off: fbmcp-messages then hears that there is nothing new, instead of failing.
        RouteGroupBuilder s = app.MapGroup("/internal/v1/message-threads").AllowAnonymous().WorksAcrossUsers().ExcludeFromDescription();
        s.MapGet("/news", News);
        s.MapPost("/news/again", Again);
        s.MapPost("/{id}/taken", Taken);
        s.MapGet("/{id}", Read);
        s.MapGet("/{id}/messages", Messages);
        s.MapGet("/{id}/house", House);
    }

    private static async Task<Ok<List<ThreadNews>>> News(int? take, MessageRelay relay, CancellationToken ct) =>
        TypedResults.Ok(await relay.NewsAsync(take, ct));

    private static async Task<NoContent> Again(MessageRelay relay, CancellationToken ct)
    {
        await relay.AgainAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> Taken(string id, ThreadTaken body, MessageRelay relay, CancellationToken ct)
    {
        await relay.TakenAsync(id, body, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<ThreadDto>, NotFound, ProblemHttpResult>> Read(string id, MessageRelay relay, CancellationToken ct) =>
        (await relay.ReadAsync(id, ct)).Ok();

    private static async Task<Results<Ok<ThreadPage>, NotFound, ProblemHttpResult>> Messages(string id, int? page, MessageRelay relay, CancellationToken ct) =>
        (await relay.MessagesAsync(id, page, ct)).Ok();

    private static async Task<Results<Ok<ThreadHouseDto>, NotFound>> House(string id, MessageRelay relay, CancellationToken ct) =>
        (await relay.HouseAsync(id, ct)).Ok();
}
