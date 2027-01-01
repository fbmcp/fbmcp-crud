// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>
/// The guests' reviews of the user's houses. A reply goes out in one way only: the owner posts the exact text that they
/// had before them. Nothing else in this service calls <see cref="ChannexClient.ReplyAsync"/>.
/// </summary>
internal sealed partial class ReviewService(
    RealEstateDbContext db, HouseAccess access, ChannexClient channex, ChannexOptions options, ReviewAiOptions ai, AiChoices<RealEstateDbContext> choice,
    TimeProvider time, ILogger<ChannelReviews> log)
{
    /// <summary>A reply that a platform does not show after this long was refused there, so it can be posted again.</summary>
    private static readonly TimeSpan RefusedAfter = TimeSpan.FromDays(3);

    private const int MaxTopics = 20;

    /// <summary>The houses asked for: one, archived or not, or all active ones. Null: it is not the user's.</summary>
    private async Task<Dictionary<Guid, string>?> Houses(Caller caller, Guid? houseId, CancellationToken ct)
    {
        Dictionary<Guid, string> houses = await access.Houses(caller, HouseAction.ReadReviews).AsNoTracking()
            .Where(h => houseId == null ? !h.Archived : h.Id == houseId).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
        return houseId is not null && houses.Count == 0 ? null : houses;
    }

    private IQueryable<Review> Owned(Caller caller, string id)
    {
        IQueryable<House> mine = access.Houses(caller, HouseAction.ChangeReviews);
        return db.Reviews.Where(r => r.Id == id && mine.Any(h => h.Id == r.HouseId));
    }

    public async Task<Outcome<PageOf<ReviewDto>>> ListAsync(
        Caller caller, Guid? houseId, string? topic, bool? good, bool? urgent, bool? replyReady, int? page, int? pageSize, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize).MaxLength("topic", topic, ReviewTopics.MaxLength);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await Houses(caller, houseId, ct) is not { } houses)
        {
            return Outcome.Missing;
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
        return new PageOf<ReviewDto>(await Dtos(rows, houses, now, ct), total);
    }

    public async Task<Outcome<ReviewSummary>> SummaryAsync(Caller caller, Guid? houseId, CancellationToken ct)
    {
        if (await Houses(caller, houseId, ct) is not { } houses)
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow(), since = now.AddMonths(-ReviewTopics.Months);
        List<Guid> ids = [.. houses.Keys];
        IQueryable<Review> all = db.Reviews.AsNoTracking().Where(r => ids.Contains(r.HouseId) && !r.Hidden);
        IQueryable<Review> year = all.Where(r => r.WrittenAt >= since);
        var platforms = await year.GroupBy(r => r.Platform)
            .Select(g => new { Platform = g.Key, Count = g.Count(), Score = g.Average(r => r.Score) }).ToListAsync(ct);
        List<TopicCount> topics = await db.CountTopicsAsync(ids, now, ct);
        ReviewTopicCountDto Of(TopicCount t) => new(t.HouseId, houses[t.HouseId], t.Topic, t.Praise, t.Complaints, t.Label, t.HasTask);
        return new ReviewSummary(
            options is { Enabled: true, Reviews: true },
            platforms.Sum(p => p.Count),
            !ai.Enabled || !await choice.IsOnAsync(ct) ? 0 : await year.CountAsync(r => r.Text != null && r.SortedAt == null && r.Attempts < ReviewWork.MaxAttempts, ct),
            await all.OpenUrgent(now).CountAsync(ct),
            await all.ReplyReady(now).CountAsync(ct),
            [.. platforms.OrderByDescending(p => p.Count).ThenBy(p => p.Platform, StringComparer.Ordinal)
                .Select(p => new ReviewPlatformDto(p.Platform, p.Count, p.Score is { } s ? Math.Round(s, 1, MidpointRounding.AwayFromZero) : null))],
            houseId is not null
                ? [.. topics.Select(Of)]
                : [.. topics.GroupBy(t => t.Topic, StringComparer.Ordinal)
                    .Select(g => new ReviewTopicCountDto(null, null, g.Key, g.Sum(t => t.Praise), g.Sum(t => t.Complaints), ReviewLabel.None, g.Any(t => t.HasTask)))
                    .OrderByDescending(t => t.Complaints).ThenByDescending(t => t.Praise).ThenBy(t => t.Topic, StringComparer.Ordinal)],
            [.. topics.Where(t => t.Label == ReviewLabel.KeepsComingUp).Select(Of)]);
    }

    public async Task<Outcome<ReviewDto>> SetTopicsAsync(Caller caller, string id, ReviewTopicsInput body, CancellationToken ct)
    {
        var checks = new Checks();
        checks.That(body.Topics.Count <= MaxTopics, "topics", $"At most {MaxTopics} subjects.")
            .That(body.Topics.All(t => ReviewTopics.Clean(t.Topic) is not null), "topics", $"A subject is a word or two, of at most {ReviewTopics.MaxLength} characters.");
        if (!checks.Ok)
        {
            return checks;
        }
        if (await Owned(caller, id).Include(r => r.Mentions).FirstOrDefaultAsync(r => !r.Hidden, ct) is not { } r)
        {
            return Outcome.Missing;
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
        return await One(r.Id, ct);
    }

    public async Task<Outcome<Done>> SeenAsync(Caller caller, string id, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        return await Owned(caller, id).ExecuteUpdateAsync(u => u.SetProperty(r => r.UrgentSeenAt, now), ct) == 0
            ? Outcome.Missing
            : Outcome.Done;
    }

    public async Task<Outcome<ReviewDto>> SaveReplyAsync(Caller caller, string id, ReviewReplyInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await Owned(caller, id).AsNoTracking().FirstOrDefaultAsync(ct) is not { } r)
        {
            return Outcome.Missing;
        }
        (Sealed reply, Sealed? kept) = await SealAsync(r, body, ct);
        int saved = !CanPost(r, time.GetUtcNow()) ? 0 : await Postable(r).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ReplyState, ReplyState.Ready).SetProperty(x => x.ReplyEnglish, x => kept != null && x.Reply == kept ? x.ReplyEnglish : null)
            .SetProperty(x => x.ReplyEdited, x => x.ReplyEdited || kept == null || x.Reply != kept).SetProperty(x => x.Reply, reply)
            .SetProperty(x => x.ReplyOutdated, false).SetProperty(x => x.ReplyError, (string?)null)
            .SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), ct);
        return saved == 0 ? Outcome.Refused(Closed) : await One(id, ct);
    }

    public async Task<Outcome<Done>> DiscardReplyAsync(Caller caller, string id, CancellationToken ct)
    {
        if (!await Owned(caller, id).AnyAsync(ct))
        {
            return Outcome.Missing;
        }
        int n = await Owned(caller, id).Where(r => r.ReplyState == ReplyState.None || r.ReplyState == ReplyState.Ready || r.ReplyState == ReplyState.Discarded)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyState, ReplyState.Discarded).SetProperty(r => r.Reply, (string?)null)
                .SetProperty(r => r.ReplyEnglish, (string?)null).SetProperty(r => r.ReplyError, (string?)null)
                .SetProperty(r => r.ReplyEdited, false).SetProperty(r => r.ReplyOutdated, false), ct);
        return n == 0 ? Outcome.Refused("The reply is already on its way.") : Outcome.Done;
    }

    public async Task<Outcome<ReviewDto>> PostReplyAsync(Caller caller, string id, ReviewReplyInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await Owned(caller, id).AsNoTracking().FirstOrDefaultAsync(ct) is not { } r)
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        string text = body.Text.Trim(), who = caller.Id;
        (Sealed reply, Sealed? kept) = await SealAsync(r, body, ct);
        // Only one press finds it still open. What follows is not broken off when the browser goes away.
        if (!CanPost(r, now) || await Postable(r).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.ReplyState, ReplyState.Sending).SetProperty(x => x.ReplyEnglish, x => kept != null && x.Reply == kept ? x.ReplyEnglish : null)
                .SetProperty(x => x.ReplyEdited, x => x.ReplyEdited || kept == null || x.Reply != kept).SetProperty(x => x.Reply, reply)
                .SetProperty(x => x.ReplyBy, who).SetProperty(x => x.ReplyAt, now).SetProperty(x => x.ReplyError, (string?)null), ct) == 0)
        {
            return Outcome.Refused(Closed);
        }
        IQueryable<Review> sending = db.Reviews.Where(x => x.Id == id && x.ReplyState == ReplyState.Sending);
        try
        {
            await channex.ReplyAsync(id, text, CancellationToken.None);
            await sending.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyState, ReplyState.Sent), CancellationToken.None);
        }
        catch (ChannexException e) when (!e.Down)
        {
            LogNotPosted(e, id);
            await sending.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyState, ReplyState.Ready).SetProperty(x => x.ReplyError, "It could not be posted. Try again later."), CancellationToken.None);
            return Outcome.Refused("The reply could not be posted. Your text is kept. Try again later.");
        }
        catch (ChannexException e)
        {
            // It may have arrived. Posting again could show it twice, so the platform is asked first, and given time to show it.
            LogNotPosted(e, id);
            DateTimeOffset look = now + ChannelReviews.Arrival + TimeSpan.FromMinutes(1);
            await db.Channels.Where(c => c.HouseId == r.HouseId).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, look), CancellationToken.None);
        }
        return await One(id, CancellationToken.None);
    }

    private const string Closed = "This review takes no reply now: it is answered already, hidden, too old, or a reply is on its way.";

    private bool CanPost(Review r, DateTimeOffset now) =>
        options is { Enabled: true, Reviews: true } && r is { Text: not null, Hidden: false, Replied: false }
        && (r.AnswerBy is null || r.AnswerBy > now)
        && (r.ReplyState is ReplyState.None or ReplyState.Ready or ReplyState.Discarded
            || (r.ReplyState == ReplyState.Sent && r.ReplyAt < now - RefusedAfter));

    /// <returns>The reply to store, and the stored one when it says the same: its translation stays.</returns>
    private async Task<(Sealed Reply, Sealed? Kept)> SealAsync(Review r, ReviewReplyInput body, CancellationToken ct)
    {
        string text = body.Text.Trim();
        return (await db.SealAsync(r, await db.OwnerOfAsync(r.HouseId, ct), x => x.Reply, text, ct), r.Reply?.Text == text ? r.Reply : null);
    }

    /// <summary>The review, as long as its reply is still as it was read.</summary>
    private IQueryable<Review> Postable(Review r) =>
        db.Reviews.Where(x => x.Id == r.Id && x.ReplyState == r.ReplyState && x.ReplyAt == r.ReplyAt && !x.Replied && !x.Hidden);

    private static Checks Check(ReviewReplyInput body) => new Checks()
        .Required("text", body.Text, ReviewModel.MaxReply)
        .That(body.Text is null || !ReviewModel.Contact(body.Text), "text", "Everyone can read it: leave out links, e-mail addresses and phone numbers.");

    private async Task<ReviewDto> One(string id, CancellationToken ct)
    {
        Review r = await db.Reviews.AsNoTracking().Include(x => x.House).FirstAsync(x => x.Id == id, ct);
        return (await Dtos([r], new() { [r.HouseId] = r.House!.Name }, time.GetUtcNow(), ct))[0];
    }

    private async Task<List<ReviewDto>> Dtos(List<Review> rows, Dictionary<Guid, string> houses, DateTimeOffset now, CancellationToken ct)
    {
        List<string> ids = [.. rows.Select(r => r.Id)];
        List<Guid> stays = [.. rows.Select(r => r.BookingId).OfType<Guid>()];
        ILookup<string, ReviewMention> topics = (await db.ReviewMentions.AsNoTracking().Where(m => ids.Contains(m.ReviewId)).ToListAsync(ct)).ToLookup(m => m.ReviewId);
        var bookings = await db.Bookings.AsNoTracking().Where(b => stays.Contains(b.Id)).Select(b => new { b.Id, b.CheckIn, b.CheckOut }).ToDictionaryAsync(b => b.Id, ct);
        return [.. rows.Select(r =>
        {
            var stay = r.BookingId is { } b ? bookings.GetValueOrDefault(b) : null;
            return new ReviewDto(r.Id, r.HouseId, houses[r.HouseId], stay?.CheckIn, stay?.CheckOut, r.Platform, r.GuestName?.Text, r.Text?.Text, r.English?.Text, r.Language,
                r.Score, JsonSerializer.Deserialize<Dictionary<string, decimal>>(r.Scores)!, r.Hidden, r.WrittenAt, r.SortedAt is not null || r.Text is null,
                r is { Urgent: true, UrgentSeenAt: null, Hidden: false } && r.WrittenAt >= now - ReviewStates.UrgentFor,
                [.. topics[r.Id].OrderBy(m => m.Good).ThenBy(m => m.Topic, StringComparer.Ordinal).Select(m => new ReviewTopicDto(m.Topic, m.Good, m.Quote?.Text))],
                new ReviewReplyDto(r.ReplyState, r.Reply?.Text, r.ReplyEnglish?.Text, r.ReplyEdited, r.ReplyOutdated, r.ReplyError, r.ReplyAt, CanPost(r, now)));
        })];
    }

    [LoggerMessage(1, LogLevel.Warning, "The reply to review {Review} was not posted.")]
    private partial void LogNotPosted(Exception e, string review);
}
