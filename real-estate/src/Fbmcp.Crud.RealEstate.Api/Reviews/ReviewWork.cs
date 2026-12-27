// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>
/// Lets the model work through the reviews: first those of the last days are sorted, then replies are drafted and
/// translated, then older ones are sorted. The list is the reviews themselves, so nothing is lost and several running
/// copies share it. No database connection is held while the model thinks.
/// </summary>
internal sealed partial class ReviewWork(RealEstateDbContext db, ReviewModel model, ReviewAiOptions options, TimeProvider time, ILogger<ReviewWork> log)
{
    /// <summary>Longer than three calls may take. After a crash the review is free again by itself.</summary>
    private static readonly TimeSpan Claim = TimeSpan.FromMinutes(10);

    /// <summary>A platform that gives no last day: a reply later than this would come as a surprise.</summary>
    public static readonly TimeSpan DraftFor = TimeSpan.FromDays(30);

    private static readonly TimeSpan New = TimeSpan.FromDays(7);

    /// <summary>After this many answers that could not be used it is left alone.</summary>
    public const int MaxAttempts = 5;

    /// <summary>An owner's own subjects that the model may pick from as well.</summary>
    private const int OwnTopics = 20;

    /// <summary>Works on one review. False: there is nothing to do now.</summary>
    /// <exception cref="ModelDownException">The model server is not there.</exception>
    public async Task<bool> NextAsync(CancellationToken ct)
    {
        if (await TakeAsync(ct) is not { } r)
        {
            return false;
        }
        try
        {
            if (r.SortedAt is null)
            {
                await SortAsync(r, ct);
            }
            else if (r.ReplyState == ReplyState.None)
            {
                await DraftAsync(r, ct);
            }
            else
            {
                await TranslateAsync(r, ct);
            }
        }
        catch (ModelAnswerException e)
        {
            LogNoAnswer(log, e, r.Id);
            DateTimeOffset later = time.GetUtcNow() + (TimeSpan.FromMinutes(1) * Math.Pow(4, r.Attempts));
            await Mine(r).ExecuteUpdateAsync(u => u.SetProperty(x => x.Attempts, x => x.Attempts + 1).SetProperty(x => x.RetryAt, later), CancellationToken.None);
        }
        finally
        {
            await db.Reviews.Where(x => x.Id == r.Id && x.ClaimedUntil == r.ClaimedUntil)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.ClaimedUntil, (DateTimeOffset?)null), CancellationToken.None);
        }
        return true;
    }

    private async Task<Review?> TakeAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), recent = now - New, draftable = now - DraftFor;
        // PostgreSQL keeps microseconds; the claim is recognised by its exact time.
        DateTimeOffset until = now + Claim;
        until = until.AddTicks(-(until.Ticks % 10));
        string? id = await TakeAsync($"sorted_at IS NULL AND text IS NOT NULL AND written_at >= {recent}", now, until, ct)
                     ?? (options.ReplyUrl is null ? null : await TakeAsync(
                         $"""
                          sorted_at IS NOT NULL AND text IS NOT NULL AND NOT replied
                          AND (reply_state = 'Ready' AND reply_english IS NULL AND language IS DISTINCT FROM 'en'
                               OR reply_state = 'None' AND written_at >= {draftable} AND (answer_by IS NULL OR answer_by > {now}))
                          """, now, until, ct))
                     ?? await TakeAsync($"sorted_at IS NULL AND text IS NOT NULL", now, until, ct);
        return id is null ? null : await db.Reviews.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.ClaimedUntil == until, ct);
    }

    /// <summary>Claims the newest of those that <paramref name="wanted"/> says. The values in it are passed as parameters.</summary>
    private async Task<string?> TakeAsync(FormattableString wanted, DateTimeOffset now, DateTimeOffset until, CancellationToken ct)
    {
        int n = wanted.ArgumentCount;
        string sql = $$"""
            UPDATE reviews SET claimed_until = {{{n}}} WHERE id = (
                SELECT id FROM reviews
                WHERE ({{wanted.Format}})
                  AND attempts < {{{n + 1}}} AND (retry_at IS NULL OR retry_at <= {{{n + 2}}}) AND (claimed_until IS NULL OR claimed_until <= {{{n + 2}}})
                ORDER BY written_at DESC, id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """;
        List<string> taken = await db.Database.SqlQueryRaw<string>(sql, [.. wanted.GetArguments()!, until, MaxAttempts, now]).ToListAsync(ct);
        return taken.Count == 0 ? null : taken[0];
    }

    /// <summary>The review, as long as it is still this worker's and has the text the model read.</summary>
    private IQueryable<Review> Mine(Review r) => db.Reviews.Where(x => x.Id == r.Id && x.ClaimedUntil == r.ClaimedUntil && x.TextVersion == r.TextVersion);

    private async Task SortAsync(Review r, CancellationToken ct)
    {
        string owner = await db.Houses.Where(h => h.Id == r.HouseId).Select(h => h.OwnerId).FirstAsync(ct);
        List<string> own = await db.ReviewMentions.Where(m => m.Review!.House!.OwnerId == owner && !ReviewTopics.Known.Contains(m.Topic))
            .GroupBy(m => m.Topic).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(OwnTopics).Select(g => g.Key).ToListAsync(ct);
        Sorted s = await model.SortAsync(r.Text!, own, ct);
        DateTimeOffset now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        int mine = await Mine(r).Where(x => !x.SortedByOwner).ExecuteUpdateAsync(u => u.SetProperty(x => x.SortedAt, now).SetProperty(x => x.Language, s.Language)
            .SetProperty(x => x.Urgent, s.Urgent).SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), CancellationToken.None);
        if (mine == 1)
        {
            await db.ReviewMentions.Where(m => m.ReviewId == r.Id).ExecuteDeleteAsync(CancellationToken.None);
            db.ReviewMentions.AddRange(s.Topics.Select(t => new ReviewMention { ReviewId = r.Id, Topic = t.Topic, Good = t.Good, Quote = t.Quote }));
            await db.SaveChangesAsync(CancellationToken.None);
        }
        await tx.CommitAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
    }

    private async Task DraftAsync(Review r, CancellationToken ct)
    {
        string reply = await model.DraftAsync(r.Text!, ct);
        DateTimeOffset now = time.GetUtcNow();
        // The owner may have written one meanwhile, here or at the platform.
        await Mine(r).Where(x => x.ReplyState == ReplyState.None && !x.Replied).ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyState, ReplyState.Ready)
            .SetProperty(x => x.Reply, reply).SetProperty(x => x.ReplyEnglish, (string?)null).SetProperty(x => x.ReplyEdited, false).SetProperty(x => x.ReplyOutdated, false)
            .SetProperty(x => x.ReplyError, (string?)null).SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), CancellationToken.None);
    }

    private async Task TranslateAsync(Review r, CancellationToken ct)
    {
        string english = await model.EnglishAsync(r.Reply!, ct);
        string? review = r.English ?? await model.EnglishAsync(r.Text!, ct);
        await Mine(r).Where(x => x.ReplyState == ReplyState.Ready && x.Reply == r.Reply).ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyEnglish, english)
            .SetProperty(x => x.English, review).SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), CancellationToken.None);
    }

    [LoggerMessage(1, LogLevel.Warning, "The model gave no usable answer for review {Review}.")]
    private static partial void LogNoAnswer(ILogger log, Exception e, string review);
}

/// <summary>Runs the work, apart from everything about bookings: when the model is down, only this waits.</summary>
internal sealed partial class ReviewWorker(IServiceScopeFactory scopes, ReviewAiOptions options, TimeProvider time, ILogger<ReviewWorker> log) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Down = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, options.Workers).Select(_ => LoopAsync(stoppingToken)));

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait = Tick;
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                wait = await scope.ServiceProvider.GetRequiredService<ReviewWork>().NextAsync(ct) ? TimeSpan.Zero : Tick;
            }
            catch (ModelDownException e)
            {
                LogDown(log, e);
                wait = Down;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                LogBroken(log, e);
                wait = Down;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await Task.Delay(wait, time, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "The model for reviews is not there. New reviews wait for it.")]
    private static partial void LogDown(ILogger log, Exception e);

    [LoggerMessage(2, LogLevel.Error, "Working on a review broke off.")]
    private static partial void LogBroken(ILogger log, Exception e);
}
