// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Ai;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Messages.Drafts;

/// <summary>What is kept of a draft with its conversation.</summary>
/// <param name="Text">Null: there is no draft, the owner has to answer.</param>
/// <param name="English">Null: the draft is in English.</param>
internal sealed record Draft(string? Text, string? English, IReadOnlyList<DraftQuestion> Questions, IReadOnlyList<DraftWarning> Warnings);

/// <param name="Asks">What the guest asks, in a few English words.</param>
/// <param name="Fact">The owner's own words that answer it; null: only the owner can answer.</param>
public sealed record DraftQuestion(string Asks, string? Fact);

/// <summary>
/// Drafts an answer to what guests wrote last, the newest first. The list is the conversations themselves, so nothing is lost
/// and several running copies share it. No database connection is held while the model thinks. A draft is only ever shown:
/// nothing here can send one.
/// </summary>
internal sealed partial class DraftWork(MessagesDbContext db, CrudClient crud, DraftModel model, AiChoices<MessagesDbContext> ai, TimeProvider time, ILogger<DraftWork> log)
{
    /// <summary>Older messages get no draft: after a new start they would be many, and nobody waits for them.</summary>
    public static readonly TimeSpan For = TimeSpan.FromDays(7);

    /// <summary>After this many answers that could not be used, the message is left to the owner.</summary>
    public const int MaxAttempts = 3;

    /// <summary>Longer than three requests may take. After a crash the conversation is free again by itself.</summary>
    private static readonly TimeSpan Claim = TimeSpan.FromMinutes(20);

    // What fits into the model together with the facts of a house.
    private const int MaxMessage = 3000;
    private const int MaxTurn = 500;
    private const int Turns = 8;

    /// <summary>Lets this server draft one answer. False: nobody waits for one now.</summary>
    /// <exception cref="ModelDownException">The model server is not there.</exception>
    public async Task<bool> NextAsync(Uri server, CancellationToken ct)
    {
        if (!await ai.IsOnAsync(ct) || await TakeAsync(ct) is not { } c)
        {
            return false;
        }
        IQueryable<Conversation> mine = db.Conversations.Where(x => x.Id == c.Id && x.DraftClaimedUntil == c.DraftClaimedUntil);
        // A message that arrived meanwhile is not answered by this draft.
        IQueryable<Conversation> same = mine.Where(x => x.LastGuestAt == c.DraftFor && x.DraftFor == c.DraftFor);
        try
        {
            (DraftState state, Draft? draft, bool urgent, string? basis) = await DraftAsync(server, c, ct);
            Sealed? json = draft is null ? null : await db.SealAsync(c, c.OwnerId, x => x.Draft, JsonSerializer.Serialize(draft, CrudHost.Json), CancellationToken.None);
            await same.ExecuteUpdateAsync(u => u.SetProperty(x => x.DraftState, state).SetProperty(x => x.Draft, json)
                .SetProperty(x => x.DraftBasis, basis).SetProperty(x => x.Urgent, urgent), CancellationToken.None);
        }
        catch (Exception e) when (e is not ModelDownException && !ct.IsCancellationRequested)
        {
            LogNoDraft(log, e, c.Id);
            DateTimeOffset later = time.GetUtcNow() + (TimeSpan.FromMinutes(1) * Math.Pow(4, c.DraftAttempts));
            // While fbmcp-crud or the key service cannot be asked, it is only tried again.
            int attempts = c.DraftAttempts + (e is ModelAnswerException or CryptographicException ? 1 : 0);
            DraftState state = attempts < MaxAttempts ? DraftState.Writing : DraftState.Nothing;
            await same.ExecuteUpdateAsync(u => u.SetProperty(x => x.DraftAttempts, attempts)
                .SetProperty(x => x.DraftRetryAt, later).SetProperty(x => x.DraftState, state), CancellationToken.None);
        }
        finally
        {
            await mine.ExecuteUpdateAsync(u => u.SetProperty(x => x.DraftClaimedUntil, (DateTimeOffset?)null), CancellationToken.None);
        }
        return true;
    }

    private async Task<Conversation?> TakeAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), since = now - For, until = now + Claim;
        // PostgreSQL keeps microseconds; the claim is recognised by its exact time.
        until = until.AddTicks(-(until.Ticks % 10));
        List<string> taken = await db.Database.SqlQuery<string>(
            $"""
             UPDATE conversations SET draft_claimed_until = {until}, draft_for = last_guest_at, draft_state = 'Writing',
                    draft_attempts = CASE WHEN draft_for = last_guest_at THEN draft_attempts ELSE 0 END
             WHERE id = (
                 SELECT id FROM conversations
                 WHERE last_guest_at >= {since} AND NOT closed
                   AND (last_owner_at IS NULL OR last_owner_at < last_guest_at) AND (done_at IS NULL OR done_at < last_guest_at)
                   AND (draft_for IS DISTINCT FROM last_guest_at OR draft_state = 'Writing' AND (draft_retry_at IS NULL OR draft_retry_at <= {now}))
                   AND (draft_claimed_until IS NULL OR draft_claimed_until <= {now})
                 ORDER BY last_guest_at DESC, id LIMIT 1 FOR UPDATE SKIP LOCKED)
             RETURNING id AS "Value"
             """).ToListAsync(ct);
        return taken.Count == 0 ? null : await db.Conversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == taken[0] && c.DraftClaimedUntil == until, ct);
    }

    private async Task<(DraftState State, Draft? Draft, bool Urgent, string? Basis)> DraftAsync(Uri server, Conversation c, CancellationToken ct)
    {
        List<Message> rows = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == c.Id && m.From != MessageFrom.Platform && m.State != MessageState.NotSent && m.Text != null && m.At <= c.DraftFor)
            .OrderByDescending(m => m.At).ThenByDescending(m => m.Id).Take(30).ToListAsync(ct);
        // Everything since the owner last wrote is one message: guests often write in several.
        List<Message> last = [.. rows.TakeWhile(m => m.From == MessageFrom.Guest).Reverse()];
        string message = string.Join('\n', last.Select(m => m.Text!.Text.Trim())).Trim();
        if (message.Length == 0 || await crud.HouseAsync(c.Id, ct) is not { } house)
        {
            return (DraftState.Nothing, null, false, null);
        }
        bool cut = message.Length > MaxMessage;
        message = Cut(message, MaxMessage);
        List<Turn> talk = [.. rows.Skip(last.Count).Take(Turns).Reverse().Select(m => new Turn(m.From == MessageFrom.Guest ? "guest" : "owner", Cut(m.Text!.Text, MaxTurn))), new Turn("guest", message)];
        string stay = Stay(house), basis = Basis(house, await db.OwnerKeyAsync(c.OwnerId, ct));

        Understood u = await model.UnderstandAsync(server, house.Facts, stay, talk, ct);
        List<DraftQuestion> questions = [.. u.Questions.Select(q => new DraftQuestion(q.Asks, q.Fact is { } i ? house.Facts[i].Text : null))];
        if (cut)
        {
            questions.Add(new DraftQuestion("The end of this long message was not read", null));
        }
        var yours = new Draft(null, null, questions, []);
        if (u.Danger)
        {
            // Here a friendly text would do harm.
            return (DraftState.Yours, yours, true, basis);
        }
        if (questions.Count == 0)
        {
            return (DraftState.Nothing, null, false, basis);
        }
        List<(string Asks, ThreadFact Fact)> answers = [.. u.Questions.Where(q => q.Fact is not null).Select(q => (q.Asks, house.Facts[q.Fact!.Value]))];
        if (answers.Count == 0 || u.Language is null)
        {
            return (DraftState.Yours, yours, false, basis);
        }
        string text = await model.WriteAsync(server, u.Language, answers, [.. questions.Where(q => q.Fact is null).Select(q => q.Asks)], ct);
        string known = string.Join('\n', answers.Select(a => $"{a.Fact.Question}\n{a.Fact.Text}\n{a.Fact.Caveat}"));
        if (!DraftCheck.Usable(text, known))
        {
            LogRefused(log, c.Id);
            return (DraftState.Yours, yours, false, basis);
        }
        string? english = u.Language == "en" ? null : await model.EnglishAsync(server, text, ct);
        return (DraftState.Ready, new Draft(text, english, questions, DraftCheck.Warnings(text, english ?? text, $"{known}\n{stay}\n{message}")), false, basis);
    }

    /// <summary>What a draft was based on. When it is another one now, the draft may be wrong, or give a code to someone who cancelled.</summary>
    public static string Basis(ThreadHouse house, OwnerKey key) =>
        key.Fingerprint("draft basis", JsonSerializer.Serialize(new { house.Booked, house.Stay, house.Facts }, CrudHost.Json));

    private static string Stay(ThreadHouse house)
    {
        static string Day(DateOnly d) => d.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture);
        string what = house.Stay is not { } s ? "No booking. This person only asks."
            : s.Status == BookingStatus.Cancelled ? "The booking was cancelled."
            : s.Status == BookingStatus.Tentative ? $"This person asks to book from {Day(s.CheckIn)} to {Day(s.CheckOut)}. It is not confirmed."
            : $"{(house.Booked ? "Confirmed booking" : "The stay is over. It was")} from {Day(s.CheckIn)} to {Day(s.CheckOut)}{(s.Guests is { } n ? string.Create(CultureInfo.InvariantCulture, $" for {n}") : "")}.";
        return $"{what} Today is {Day(house.Today)}.";
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];

    [LoggerMessage(1, LogLevel.Warning, "No answer could be drafted for conversation {Conversation}.")]
    private static partial void LogNoDraft(ILogger log, Exception e, string conversation);

    [LoggerMessage(2, LogLevel.Information, "The draft for conversation {Conversation} had an address or a number in it that is in no fact. It is not shown.")]
    private static partial void LogRefused(ILogger log, string conversation);
}

/// <summary>
/// Runs the work. Each model server has a loop of its own that takes the next message when the last one is done, so a fast
/// server does more and none is handed work while it is busy. When one is down, the others go on.
/// </summary>
internal sealed partial class DraftWorker(IServiceScopeFactory scopes, AiOptions options, TimeProvider time, ILogger<DraftWorker> log) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Down = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(options.Urls.Select(u => LoopAsync(u, stoppingToken)));

    private async Task LoopAsync(Uri server, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                wait = await scope.ServiceProvider.GetRequiredService<DraftWork>().NextAsync(server, ct) ? TimeSpan.Zero : Tick;
            }
            catch (ModelDownException e)
            {
                LogDown(log, e, server);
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
            await Task.Delay(wait, time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "The model at {Server} is not there. Messages can be answered without a draft meanwhile.")]
    private static partial void LogDown(ILogger log, Exception e, Uri server);

    [LoggerMessage(2, LogLevel.Error, "Drafting an answer broke off.")]
    private static partial void LogBroken(ILogger log, Exception e);
}
