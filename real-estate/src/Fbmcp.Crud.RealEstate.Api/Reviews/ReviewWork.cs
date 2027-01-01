// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Ai;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>
/// Lets the models work through the reviews, the newest first: some sort them, others draft replies and translate. The
/// list is the reviews themselves, so nothing is lost and several running copies share it. No database connection is held
/// while a model thinks.
/// </summary>
internal sealed partial class ReviewWork(RealEstateDbContext db, ReviewModel model, AiChoices<RealEstateDbContext> ai, TimeProvider time, ILogger<ReviewWork> log)
{
    /// <summary>Longer than three calls may take. After a crash the review is free again by itself.</summary>
    private static readonly TimeSpan Claim = TimeSpan.FromMinutes(10);

    /// <summary>A platform that gives no last day: a reply later than this would come as a surprise.</summary>
    public static readonly TimeSpan DraftFor = TimeSpan.FromDays(30);

    /// <summary>After this many answers that could not be used it is left alone.</summary>
    public const int MaxAttempts = 5;

    /// <summary>An owner's own subjects that the model may pick from as well.</summary>
    private const int OwnTopics = 20;

    /// <summary>Lets this server work on one review. False: there is nothing for it to do now.</summary>
    /// <exception cref="ModelDownException">The model server is not there.</exception>
    public async Task<bool> NextAsync(ModelServer server, CancellationToken ct)
    {
        if (!await ai.IsOnAsync(ct) || await TakeAsync(server.Sorts, ct) is not { } r)
        {
            return false;
        }
        try
        {
            if (server.Sorts)
            {
                await SortAsync(server.Url, r, ct);
            }
            else if (r.ReplyState == ReplyState.None)
            {
                await DraftAsync(server.Url, r, ct);
            }
            else
            {
                await TranslateAsync(server.Url, r, ct);
            }
        }
        catch (Exception e) when (e is ModelAnswerException or CryptographicException)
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

    private async Task<Review?> TakeAsync(bool sorts, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), draftable = now - DraftFor;
        // PostgreSQL keeps microseconds; the claim is recognised by its exact time.
        DateTimeOffset until = now + Claim;
        until = until.AddTicks(-(until.Ticks % 10));
        string? id = sorts
            ? await TakeAsync($"sorted_at IS NULL AND text IS NOT NULL", now, until, ct)
            : await TakeAsync(
                $"""
                 sorted_at IS NOT NULL AND text IS NOT NULL AND NOT replied
                 AND (reply_state = 'Ready' AND reply_english IS NULL AND language IS DISTINCT FROM 'en'
                      OR reply_state = 'None' AND written_at >= {draftable} AND (answer_by IS NULL OR answer_by > {now}))
                 """, now, until, ct);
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

    private Task<string> OwnerAsync(Review r, CancellationToken ct) =>
        db.Houses.Where(h => h.Id == r.HouseId).Select(h => h.OwnerId).FirstAsync(ct);

    private async Task SortAsync(Uri server, Review r, CancellationToken ct)
    {
        string owner = await OwnerAsync(r, ct);
        IQueryable<House> theirs = db.Houses.OwnedBy(owner);
        List<string> own = await db.ReviewMentions.Where(m => theirs.Any(h => h.Id == m.Review!.HouseId) && !ReviewTopics.Known.Contains(m.Topic))
            .GroupBy(m => m.Topic).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(OwnTopics).Select(g => g.Key).ToListAsync(ct);
        Sorted s = await model.SortAsync(server, r.Text!.Text, own, ct);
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

    private async Task DraftAsync(Uri server, Review r, CancellationToken ct)
    {
        string text = await model.DraftAsync(server, r.Text!.Text, ct);
        Sealed reply = await db.SealAsync(r, await OwnerAsync(r, ct), x => x.Reply, text, ct);
        DateTimeOffset now = time.GetUtcNow();
        // The owner may have written one meanwhile, here or at the platform.
        await Mine(r).Where(x => x.ReplyState == ReplyState.None && !x.Replied).ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyState, ReplyState.Ready)
            .SetProperty(x => x.Reply, reply).SetProperty(x => x.ReplyEnglish, (string?)null).SetProperty(x => x.ReplyEdited, false).SetProperty(x => x.ReplyOutdated, false)
            .SetProperty(x => x.ReplyError, (string?)null).SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), CancellationToken.None);
    }

    private async Task TranslateAsync(Uri server, Review r, CancellationToken ct)
    {
        string owner = await OwnerAsync(r, ct);
        string reply = await model.EnglishAsync(server, r.Reply!.Text, ct);
        Sealed english = await db.SealAsync(r, owner, x => x.ReplyEnglish, reply, ct);
        Sealed? review = r.English;
        if (review is null && await model.EnglishAsync(server, r.Text!.Text, ct) is { } text)
        {
            review = await db.SealAsync(r, owner, x => x.English, text, ct);
        }
        await Mine(r).Where(x => x.ReplyState == ReplyState.Ready && x.Reply == r.Reply).ExecuteUpdateAsync(u => u.SetProperty(x => x.ReplyEnglish, english)
            .SetProperty(x => x.English, review).SetProperty(x => x.Attempts, 0).SetProperty(x => x.RetryAt, (DateTimeOffset?)null), CancellationToken.None);
    }

    [LoggerMessage(1, LogLevel.Warning, "Review {Review} could not be worked on.")]
    private static partial void LogNoAnswer(ILogger log, Exception e, string review);
}

/// <summary>
/// Runs the work, apart from everything about bookings: when a model is down, only its own work waits. Each server has a
/// loop of its own that takes the next review when the last one is done, so a fast server does more and none is handed
/// work while it is busy.
/// </summary>
internal sealed partial class ReviewWorker(IServiceScopeFactory scopes, ReviewAiOptions options, TimeProvider time, ILogger<ReviewWorker> log) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Down = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(options.Servers.Select(s => LoopAsync(s, stoppingToken)));

    private async Task LoopAsync(ModelServer server, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait = Tick;
            try
            {
                await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                wait = await scope.ServiceProvider.GetRequiredService<ReviewWork>().NextAsync(server, ct) ? TimeSpan.Zero : Tick;
            }
            catch (ModelDownException e)
            {
                LogDown(log, e, server.Url);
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

    [LoggerMessage(1, LogLevel.Warning, "The model for reviews at {Server} is not there. Its work waits for it, or another one does it.")]
    private static partial void LogDown(ILogger log, Exception e, Uri server);

    [LoggerMessage(2, LogLevel.Error, "Working on a review broke off.")]
    private static partial void LogBroken(ILogger log, Exception e);
}
