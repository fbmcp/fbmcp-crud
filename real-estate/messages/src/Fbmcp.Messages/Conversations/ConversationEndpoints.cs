// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.OpenApi;

namespace Fbmcp.Messages.Conversations;

/// <summary>The routes of the guests' conversations.</summary>
internal static class ConversationEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/conversations").WithTags("Conversations");
        g.MapGet("", List).WithName("listConversations");
        g.MapGet("/summary", Summary).WithName("getMessagesSummary");
        g.MapPost("/check", Check).WithName("checkMessages");
        g.MapGet("/{id}", Get).WithName("getConversation");
        g.MapPost("/{id}/opened", Opened).WithName("openConversation");
        g.MapPost("/{id}/done", Done).WithName("markConversationDone");
        g.MapPost("/{id}/messages", Write).WithName("writeMessage");
        g.MapGet("/{id}/messages/{messageId:guid}/files/{number:int}", File).WithName("getMessageFile").AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Responses = new OpenApiResponses
            {
                ["200"] = new OpenApiResponse
                {
                    Description = "The file",
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
                    {
                        ["application/octet-stream"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } },
                    },
                },
            };
            return Task.CompletedTask;
        });
    }

    /// <summary>The conversations, the one with the latest message first.</summary>
    /// <param name="waiting">True: only those that wait for the owner's answer.</param>
    /// <param name="houseId">Of one house.</param>
    /// <param name="bookingId">About one stay.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 200; absent: 50.</param>
    private static async Task<Results<Ok<PageOf<ConversationDto>>, ValidationProblem, ProblemHttpResult>> List(
        bool? waiting, Guid? houseId, Guid? bookingId, int? page, int? pageSize, ClaimsPrincipal user, ConversationService conversations, CancellationToken ct) =>
        (await conversations.ListAsync(user.Caller(), waiting, houseId, bookingId, page, pageSize, ct)).Ok();

    private static async Task<Ok<MessagesSummary>> Summary(ClaimsPrincipal user, ConversationService conversations, CancellationToken ct) =>
        TypedResults.Ok(await conversations.SummaryAsync(user.Caller(), ct));

    /// <summary>Asks the platforms whether anything is new. What they have arrives soon after.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Check(ConversationService conversations, CancellationToken ct) =>
        (await conversations.CheckAsync(ct)).NoContent();

    /// <param name="count">How many of the newest messages, 1 to 1000; absent: 100.</param>
    private static async Task<Results<Ok<ConversationDetail>, ValidationProblem, NotFound>> Get(
        string id, int? count, ClaimsPrincipal user, ConversationService conversations, CancellationToken ct) =>
        (await conversations.GetAsync(user.Caller(), id, count, ct)).Ok();

    /// <summary>The owner looks at it. What they wrote in the platform's own app since is fetched too.</summary>
    private static async Task<Results<NoContent, NotFound>> Opened(string id, ClaimsPrincipal user, ConversationService conversations, CancellationToken ct) =>
        (await conversations.OpenedAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>What the guest wrote last needs no answer.</summary>
    private static async Task<Results<NoContent, NotFound>> Done(string id, ClaimsPrincipal user, ConversationService conversations, CancellationToken ct) =>
        (await conversations.DoneAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>Sends exactly this text to the guest. When the answer is <c>unsure</c>, it is being checked whether it arrived.</summary>
    private static async Task<Results<Ok<MessageDto>, ValidationProblem, NotFound, Conflict<string>>> Write(
        string id, MessageInput body, ClaimsPrincipal user, ConversationService conversations, CancellationToken ct) =>
        (await conversations.WriteAsync(user.Caller(), id, body, ct)).Ok();

    private static async Task<IResult> File(
        string id, Guid messageId, int number, HttpContext http, ClaimsPrincipal user, ConversationService conversations, CancellationToken ct)
    {
        Outcome<HttpResponseMessage> found = await conversations.FileAsync(user.Caller(), id, messageId, number, ct);
        if (found.Value is not { } file)
        {
            return Results.StatusCode(found.Failure == Failure.Unavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound);
        }
        http.Response.RegisterForDispose(file);
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Stream(await file.Content.ReadAsStreamAsync(ct), file.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
    }
}
