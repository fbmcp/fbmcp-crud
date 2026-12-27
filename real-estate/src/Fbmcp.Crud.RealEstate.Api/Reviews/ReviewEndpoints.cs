// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using System.Text.Json;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>
/// The guests' reviews of the user's houses. A reply goes out in one way only: the owner posts the exact text that they
/// had before them. Nothing else in this service calls <see cref="ChannexClient.ReplyAsync"/>.
/// </summary>
internal static partial class ReviewEndpoints
{
    /// <summary>How long an old danger is still brought up.</summary>
    private static readonly TimeSpan UrgentFor = TimeSpan.FromDays(30);

    /// <summary>A reply that a platform does not show after this long was refused there, so it can be posted again.</summary>
    private static readonly TimeSpan RefusedAfter = TimeSpan.FromDays(3);

    private const int MaxTopics = 20;

    public static void AddServices(IServiceCollection s, IConfiguration config)
    {
        // Read when first used, so the tests' settings count too.
        s.AddSingleton(_ => ReviewAiOptions.Read(config));
        s.AddScoped<ReviewWork>();
        // A long review on a server without a graphics card.
        s.AddHttpClient<ReviewModel>(http => http.Timeout = TimeSpan.FromMinutes(3))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        if (ReviewAiOptions.Read(config).Enabled)
        {
            s.AddHostedService<ReviewWorker>();
        }
    }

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

    public static IQueryable<Review> OpenUrgent(this IQueryable<Review> q, DateTimeOffset now)
    {
        DateTimeOffset since = now - UrgentFor;
        return q.Where(r => r.Urgent && !r.Hidden && r.UrgentSeenAt == null && r.WrittenAt >= since);
    }

    /// <summary>Those whose reply waits to be read and can still be posted.</summary>
    public static IQueryable<Review> ReplyReady(this IQueryable<Review> q, DateTimeOffset now) =>
        q.Where(r => r.ReplyState == ReplyState.Ready && !r.Replied && !r.Hidden && (r.AnswerBy == null || r.AnswerBy > now));

    /// <summary>The houses asked for: one, archived or not, or all active ones. Null: it is not the user's.</summary>
    private static async Task<Dictionary<Guid, string>?> Houses(RealEstateDbContext db, ClaimsPrincipal user, Guid? houseId, CancellationToken ct)
    {
        string owner = user.OwnerId();
        Dictionary<Guid, string> houses = await db.Houses.AsNoTracking()
            .Where(h => h.OwnerId == owner && (houseId == null ? !h.Archived : h.Id == houseId)).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
        return houseId is not null && houses.Count == 0 ? null : houses;
    }

    private static IQueryable<Review> Owned(RealEstateDbContext db, ClaimsPrincipal user, string id)
    {
        string owner = user.OwnerId();
        return db.Reviews.Where(r => r.Id == id && r.House!.OwnerId == owner);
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
        Guid? houseId, string? topic, bool? good, bool? urgent, bool? replyReady, int? page, int? pageSize,
        ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize).MaxLength("topic", topic, ReviewTopics.MaxLength);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (await Houses(db, user, houseId, ct) is not { } houses)
        {
            return TypedResults.NotFound();
        }
        DateTimeOffset now = time.GetUtcNow();
        List<Guid> ids = [.. houses.Keys];
        IQueryable<Review> q = db.Reviews.AsNoTracking().Where(r => ids.Contains(r.HouseId));
        if (ReviewTopics.Clean(topic) is { } named)
        {
            string[] counted = [.. (await db.CountedAsync(ids, named, now, ct)).Where(m => good is null || m.Good == good).Select(m => m.ReviewId).Distinct()];
            q = q.Where(r => counted.Contains(r.Id));
        }
        if (urgent == true)
        {
            q = q.OpenUrgent(now);
        }
        if (replyReady == true)
        {
            q = q.ReplyReady(now);
        }
        (List<Review> rows, int total) = await q.OrderByDescending(r => r.WrittenAt).ThenBy(r => r.Id).PageAsync(page, pageSize, ct);
        return TypedResults.Ok(new PageOf<ReviewDto>(await Dtos(db, rows, houses, options, now, ct), total));
    }

    private static async Task<Results<Ok<ReviewSummary>, NotFound>> Summary(
        Guid? houseId, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, ReviewAiOptions ai, TimeProvider time, CancellationToken ct)
    {
        if (await Houses(db, user, houseId, ct) is not { } houses)
        {
            return TypedResults.NotFound();
        }
        DateTimeOffset now = time.GetUtcNow(), since = now.AddMonths(-ReviewTopics.Months);
        List<Guid> ids = [.. houses.Keys];
        IQueryable<Review> all = db.Reviews.AsNoTracking().Where(r => ids.Contains(r.HouseId) && !r.Hidden);
        IQueryable<Review> year = all.Where(r => r.WrittenAt >= since);
        var platforms = await year.GroupBy(r => r.Platform)
            .Select(g => new { Platform = g.Key, Count = g.Count(), Score = g.Average(r => r.Score) }).ToListAsync(ct);
        List<TopicCount> topics = await db.CountTopicsAsync(ids, now, ct);
        ReviewTopicCountDto Of(TopicCount t) => new(t.HouseId, houses[t.HouseId], t.Topic, t.Praise, t.Complaints, t.Label, t.HasTask);
        return TypedResults.Ok(new ReviewSummary(
            options is { Enabled: true, Reviews: true },
            platforms.Sum(p => p.Count),
            !ai.Enabled ? 0 : await year.CountAsync(r => r.Text != null && r.SortedAt == null && r.Attempts < ReviewWork.MaxAttempts, ct),
            await all.OpenUrgent(now).CountAsync(ct),
            await all.ReplyReady(now).CountAsync(ct),
            [.. platforms.OrderByDescending(p => p.Count).ThenBy(p => p.Platform, StringComparer.Ordinal)
                .Select(p => new ReviewPlatformDto(p.Platform, p.Count, p.Score is { } s ? Math.Round(s, 1, MidpointRounding.AwayFromZero) : null))],
            houseId is not null
                ? [.. topics.Select(Of)]
                : [.. topics.GroupBy(t => t.Topic, StringComparer.Ordinal)
                    .Select(g => new ReviewTopicCountDto(null, null, g.Key, g.Sum(t => t.Praise), g.Sum(t => t.Complaints), ReviewLabel.None, g.Any(t => t.HasTask)))
                    .OrderByDescending(t => t.Complaints).ThenByDescending(t => t.Praise).ThenBy(t => t.Topic, StringComparer.Ordinal)],
            [.. topics.Where(t => t.Label == ReviewLabel.KeepsComingUp).Select(Of)]));
    }

    /// <summary>The owner corrects the subjects. From then on they stay as they are.</summary>
    private static async Task<Results<Ok<ReviewDto>, ValidationProblem, NotFound>> SetTopics(
        string id, ReviewTopicsInput body, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, TimeProvider time, CancellationToken ct)
    {
        var checks = new Checks();
        checks.That(body.Topics.Count <= MaxTopics, "topics", $"At most {MaxTopics} subjects.")
            .That(body.Topics.All(t => ReviewTopics.Clean(t.Topic) is not null), "topics", $"A subject is a word or two, of at most {ReviewTopics.MaxLength} characters.");
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (await Owned(db, user, id).Include(r => r.Mentions).FirstOrDefaultAsync(r => !r.Hidden, ct) is not { } r)
        {
            return TypedResults.NotFound();
        }
        HashSet<(string Topic, bool Good)> wanted = [.. body.Topics.Select(t => (ReviewTopics.Clean(t.Topic)!, t.Good))];
        r.Mentions.RemoveAll(m => !wanted.Contains((m.Topic, m.Good)));
        foreach ((string topic, bool good) in wanted.Where(w => !r.Mentions.Exists(m => m.Topic == w.Topic && m.Good == w.Good)))
        {
            r.Mentions.Add(new ReviewMention { ReviewId = r.Id, Topic = topic, Good = good });
        }
        r.SortedByOwner = true;
        r.SortedAt ??= time.GetUtcNow();
        r.Attempts = 0;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await One(db, r.Id, options, time, ct));
    }

    /// <summary>The owner has dealt with what was urgent in it.</summary>
    private static async Task<Results<NoContent, NotFound>> Seen(string id, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        return await Owned(db, user, id).ExecuteUpdateAsync(u => u.SetProperty(r => r.UrgentSeenAt, now), ct) == 0
            ? TypedResults.NotFound()
            : TypedResults.NoContent();
    }

    /// <summary>Keeps the owner's own text, without posting it.</summary>
    private static async Task<Results<Ok<ReviewDto>, ValidationProblem, NotFound, Conflict<string>>> SaveReply(
        string id, ReviewReplyInput body, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (await Owned(db, user, id).AsNoTracking().FirstOrDefaultAsync(ct) is not { } r)
        {
            return TypedResults.NotFound();
        }
        string text = body.Text.Trim();
        int saved = !CanPost(r, options, time.GetUtcNow()) ? 0 : await Postable(db, r).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ReplyState, ReplyState.Ready).SetProperty(x => x.ReplyEnglish, x => x.Reply == text ? x.ReplyEnglish : null)
            .SetProperty(x => x.ReplyEdited, x => x.ReplyEdited || x.Reply != text).SetProperty(x => x.Reply, text)
            .SetProperty(x => x.ReplyOutdated, false).SetProperty(x => x.ReplyError, (string?)null)
            .SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), ct);
        return saved == 0 ? TypedResults.Conflict(Closed) : TypedResults.Ok(await One(db, id, options, time, ct));
    }

    /// <summary>Throws the text away. No new one is drafted for this review.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> DiscardReply(
        string id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        if (!await Owned(db, user, id).AnyAsync(ct))
        {
            return TypedResults.NotFound();
        }
        int n = await Owned(db, user, id).Where(r => r.ReplyState == ReplyState.None || r.ReplyState == ReplyState.Ready || r.ReplyState == ReplyState.Discarded)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyState, ReplyState.Discarded).SetProperty(r => r.Reply, (string?)null)
                .SetProperty(r => r.ReplyEnglish, (string?)null).SetProperty(r => r.ReplyError, (string?)null)
                .SetProperty(r => r.ReplyEdited, false).SetProperty(r => r.ReplyOutdated, false), ct);
        return n == 0 ? TypedResults.Conflict("The reply is already on its way.") : TypedResults.NoContent();
    }

    /// <summary>
    /// The owner approved this text: it goes to the platform, where everyone can read it. Pressing twice posts once.
    /// </summary>
    private static async Task<Results<Ok<ReviewDto>, ValidationProblem, NotFound, Conflict<string>>> PostReply(
        string id, ReviewReplyInput body, ClaimsPrincipal user, RealEstateDbContext db, ChannexClient channex, ChannexOptions options,
        TimeProvider time, ILogger<ChannelReviews> log, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (await Owned(db, user, id).AsNoTracking().FirstOrDefaultAsync(ct) is not { } r)
        {
            return TypedResults.NotFound();
        }
        DateTimeOffset now = time.GetUtcNow();
        string text = body.Text.Trim(), who = user.OwnerId();
        // Only one press finds it still open. What follows is not broken off when the browser goes away.
        if (!CanPost(r, options, now) || await Postable(db, r).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.ReplyState, ReplyState.Sending).SetProperty(x => x.ReplyEnglish, x => x.Reply == text ? x.ReplyEnglish : null)
                .SetProperty(x => x.ReplyEdited, x => x.ReplyEdited || x.Reply != text).SetProperty(x => x.Reply, text)
                .SetProperty(x => x.ReplyBy, who).SetProperty(x => x.ReplyAt, now).SetProperty(x => x.ReplyError, (string?)null), ct) == 0)
        {
            return TypedResults.Conflict(Closed);
        }
        IQueryable<Review> sending = db.Reviews.Where(x => x.Id == id && x.ReplyState == ReplyState.Sending);
        try
        {
            await channex.ReplyAsync(id, text, CancellationToken.None);
            await sending.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyState, ReplyState.Sent), CancellationToken.None);
        }
        catch (ChannexException e) when (!e.Down)
        {
            LogNotPosted(log, e, id);
            await sending.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyState, ReplyState.Ready).SetProperty(x => x.ReplyError, "It could not be posted. Try again later."), CancellationToken.None);
            return TypedResults.Conflict("The reply could not be posted. Your text is kept. Try again later.");
        }
        catch (ChannexException e)
        {
            // It may have arrived. Posting again could show it twice, so the platform is asked first, and given time to show it.
            LogNotPosted(log, e, id);
            DateTimeOffset look = now + ChannelReviews.Arrival + TimeSpan.FromMinutes(1);
            await db.Channels.Where(c => c.HouseId == r.HouseId).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, look), CancellationToken.None);
        }
        return TypedResults.Ok(await One(db, id, options, time, CancellationToken.None));
    }

    private const string Closed = "This review takes no reply now: it is answered already, hidden, too old, or a reply is on its way.";

    private static bool CanPost(Review r, ChannexOptions options, DateTimeOffset now) =>
        options is { Enabled: true, Reviews: true } && r is { Text: not null, Hidden: false, Replied: false }
        && (r.AnswerBy is null || r.AnswerBy > now)
        && (r.ReplyState is ReplyState.None or ReplyState.Ready or ReplyState.Discarded
            || (r.ReplyState == ReplyState.Sent && r.ReplyAt < now - RefusedAfter));

    /// <summary>The review, as long as its reply is still as it was read.</summary>
    private static IQueryable<Review> Postable(RealEstateDbContext db, Review r) =>
        db.Reviews.Where(x => x.Id == r.Id && x.ReplyState == r.ReplyState && x.ReplyAt == r.ReplyAt && !x.Replied && !x.Hidden);

    private static Checks Check(ReviewReplyInput body) => new Checks()
        .Required("text", body.Text, ReviewModel.MaxReply)
        .That(body.Text is null || !ReviewModel.Contact(body.Text), "text", "Everyone can read it: leave out links, e-mail addresses and phone numbers.");

    private static async Task<ReviewDto> One(RealEstateDbContext db, string id, ChannexOptions options, TimeProvider time, CancellationToken ct)
    {
        Review r = await db.Reviews.AsNoTracking().Include(x => x.House).FirstAsync(x => x.Id == id, ct);
        return (await Dtos(db, [r], new() { [r.HouseId] = r.House!.Name }, options, time.GetUtcNow(), ct))[0];
    }

    private static async Task<List<ReviewDto>> Dtos(
        RealEstateDbContext db, List<Review> rows, Dictionary<Guid, string> houses, ChannexOptions options, DateTimeOffset now, CancellationToken ct)
    {
        List<string> ids = [.. rows.Select(r => r.Id)];
        List<Guid> stays = [.. rows.Select(r => r.BookingId).OfType<Guid>()];
        ILookup<string, ReviewMention> topics = (await db.ReviewMentions.AsNoTracking().Where(m => ids.Contains(m.ReviewId)).ToListAsync(ct)).ToLookup(m => m.ReviewId);
        var bookings = await db.Bookings.AsNoTracking().Where(b => stays.Contains(b.Id)).Select(b => new { b.Id, b.CheckIn, b.CheckOut }).ToDictionaryAsync(b => b.Id, ct);
        return [.. rows.Select(r =>
        {
            var stay = r.BookingId is { } b ? bookings.GetValueOrDefault(b) : null;
            return new ReviewDto(r.Id, r.HouseId, houses[r.HouseId], stay?.CheckIn, stay?.CheckOut, r.Platform, r.GuestName, r.Text, r.English, r.Language,
                r.Score, JsonSerializer.Deserialize<Dictionary<string, decimal>>(r.Scores)!, r.Hidden, r.WrittenAt, r.SortedAt is not null || r.Text is null,
                r is { Urgent: true, UrgentSeenAt: null, Hidden: false } && r.WrittenAt >= now - UrgentFor,
                [.. topics[r.Id].OrderBy(m => m.Good).ThenBy(m => m.Topic, StringComparer.Ordinal).Select(m => new ReviewTopicDto(m.Topic, m.Good, m.Quote))],
                new ReviewReplyDto(r.ReplyState, r.Reply, r.ReplyEnglish, r.ReplyEdited, r.ReplyOutdated, r.ReplyError, r.ReplyAt, CanPost(r, options, now)));
        })];
    }

    [LoggerMessage(1, LogLevel.Warning, "The reply to review {Review} was not posted.")]
    private static partial void LogNotPosted(ILogger log, Exception e, string review);
}
