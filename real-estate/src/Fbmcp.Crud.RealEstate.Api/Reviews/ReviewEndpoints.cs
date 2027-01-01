// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>The routes of the guests' reviews.</summary>
internal static class ReviewEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/reviews").WithTags("Reviews");
        g.MapGet("", List).WithName("listReviews");
        g.MapGet("/summary", Summary).WithName("getReviewSummary");
        g.MapPut("/{id}/topics", SetTopics).WithName("setReviewTopics");
        g.MapPost("/{id}/seen", Seen).WithName("markReviewSeen");
        g.MapPut("/{id}/reply", SaveReply).WithName("saveReviewReply");
        g.MapDelete("/{id}/reply", DiscardReply).WithName("discardReviewReply");
        g.MapPost("/{id}/reply", PostReply).WithName("postReviewReply");
    }

    /// <summary>The reviews, the newest first.</summary>
    /// <param name="houseId">Of one house; absent: of all active ones.</param>
    /// <param name="topic">Only those that count in the figures of this subject: of the last 12 months, and complaints since its last task was done.</param>
    /// <param name="good">With a subject: only those that praise it (true) or complain about it (false).</param>
    /// <param name="urgent">True: only those that tell of a danger the owner has not dealt with.</param>
    /// <param name="replyReady">True: only those whose reply waits to be read and posted.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<ReviewDto>>, ValidationProblem, NotFound>> List(
        Guid? houseId, string? topic, bool? good, bool? urgent, bool? replyReady, int? page, int? pageSize, ClaimsPrincipal user,
        ReviewService reviews, CancellationToken ct) =>
        (await reviews.ListAsync(user.Caller(), houseId, topic, good, urgent, replyReady, page, pageSize, ct)).Ok();

    private static async Task<Results<Ok<ReviewSummary>, NotFound>> Summary(Guid? houseId, ClaimsPrincipal user, ReviewService reviews, CancellationToken ct) =>
        (await reviews.SummaryAsync(user.Caller(), houseId, ct)).Ok();

    /// <summary>The owner corrects the subjects. From then on they stay as they are.</summary>
    private static async Task<Results<Ok<ReviewDto>, ValidationProblem, NotFound>> SetTopics(
        string id, ReviewTopicsInput body, ClaimsPrincipal user, ReviewService reviews, CancellationToken ct) =>
        (await reviews.SetTopicsAsync(user.Caller(), id, body, ct)).Ok();

    /// <summary>The owner has dealt with what was urgent in it.</summary>
    private static async Task<Results<NoContent, NotFound>> Seen(string id, ClaimsPrincipal user, ReviewService reviews, CancellationToken ct) =>
        (await reviews.SeenAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>Keeps the owner's own text, without posting it.</summary>
    private static async Task<Results<Ok<ReviewDto>, ValidationProblem, NotFound, Conflict<string>>> SaveReply(
        string id, ReviewReplyInput body, ClaimsPrincipal user, ReviewService reviews, CancellationToken ct) =>
        (await reviews.SaveReplyAsync(user.Caller(), id, body, ct)).Ok();

    /// <summary>Throws the text away. No new one is drafted for this review.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> DiscardReply(
        string id, ClaimsPrincipal user, ReviewService reviews, CancellationToken ct) =>
        (await reviews.DiscardReplyAsync(user.Caller(), id, ct)).NoContent();

    /// <summary>
    /// The owner approved this text: it goes to the platform, where everyone can read it. Pressing twice posts once.
    /// </summary>
    private static async Task<Results<Ok<ReviewDto>, ValidationProblem, NotFound, Conflict<string>>> PostReply(
        string id, ReviewReplyInput body, ClaimsPrincipal user, ReviewService reviews, CancellationToken ct) =>
        (await reviews.PostReplyAsync(user.Caller(), id, body, ct)).Ok();
}
