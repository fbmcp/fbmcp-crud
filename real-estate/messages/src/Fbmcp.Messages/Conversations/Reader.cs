// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Core;
using Fbmcp.Messages.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Messages.Conversations;

/// <summary>
/// Keeps the conversations as they are at the platforms. fbmcp-crud names those that changed, and names them again until they
/// are read, so nothing is lost while either service is down.
/// </summary>
internal sealed partial class Reader(MessagesDbContext db, CrudClient crud, TimeProvider time, ILogger<Reader> log)
{
    private const long Key = 0x4D53_4753_01;
    private const int Batch = 20;

    /// <summary>A message on its way for this long has lost its sender: the service stopped meanwhile.</summary>
    internal static readonly TimeSpan Lost = TimeSpan.FromMinutes(3);

    /// <summary>A message that the platform does not show after this long did not arrive.</summary>
    internal static readonly TimeSpan Arrival = TimeSpan.FromHours(1);

    private static readonly TimeSpan LookAgain = TimeSpan.FromMinutes(5);

    /// <summary>Everything of a conversation that is encrypted.</summary>
    private static readonly Dictionary<Type, string> Texts = new() { [typeof(Conversation)] = "id = @id", [typeof(Message)] = "conversation_id = @id" };

    /// <summary>The clocks here and there may differ a little.</summary>
    private static readonly TimeSpan Clocks = TimeSpan.FromMinutes(10);

    /// <summary>Asks for everything again when nothing is kept here: a new installation, or a lost database.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        if (!await db.Conversations.AnyAsync(ct))
        {
            await crud.AgainAsync(ct);
        }
    }

    /// <returns>Whether more is waiting.</returns>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        // One running copy at a time. The lock belongs to the connection, so it stays open.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({Key}) AS \"Value\"").SingleAsync(ct))
            {
                return false;
            }
            try
            {
                bool more = await NewsAsync(ct);
                return await DueAsync(ct) || more;
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({Key})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<bool> NewsAsync(CancellationToken ct)
    {
        IReadOnlyList<ThreadNews> news = await crud.NewsAsync(Batch, ct);
        foreach (ThreadNews n in news)
        {
            bool ok = true;
            if (n.Gone)
            {
                await db.Conversations.Where(c => c.Id == n.Id).ExecuteDeleteAsync(ct);
            }
            else if (n.OwnerId is { } owner)
            {
                ok = await TryReadAsync(n.Id, owner, n.HouseId, ct);
            }
            await crud.TakenAsync(n, ok, ct);
        }
        return news.Count == Batch;
    }

    /// <summary>Those that someone wants read again: the owner opened one, or a message of theirs is not confirmed.</summary>
    private async Task<bool> DueAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), later = now + LookAgain;
        var due = await db.Conversations.AsNoTracking().Where(c => c.ReadAgainAt <= now).OrderBy(c => c.ReadAgainAt).Take(Batch)
            .Select(c => new { c.Id, c.OwnerId, c.HouseId }).ToListAsync(ct);
        foreach (var c in due)
        {
            // Set before, so one that cannot be read does not hold up the others.
            await db.Conversations.Where(x => x.Id == c.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ReadAgainAt, later), ct);
            await TryReadAsync(c.Id, c.OwnerId, c.HouseId, ct);
        }
        return due.Count == Batch;
    }

    private async Task<bool> TryReadAsync(string id, string owner, Guid house, CancellationToken ct)
    {
        try
        {
            await ReadAsync(id, owner, house, ct);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or DbUpdateException or System.Text.Json.JsonException
            or KeysUnavailableException or CryptographicException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogNotRead(log, e, id);
            return false;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// The house of a conversation got another owner. That is only ever done for people who own it from now on together with
    /// everyone who owned it before, so what was said goes with it and is encrypted for them. Nothing is asked of the platform:
    /// the house is taken off it first, and it may not know the conversation any more.
    /// </summary>
    private async Task MoveAsync(string id, string owner, Guid house, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        if (await LockAsync(db, id, ct) is { } c && c.HouseId == house && !c.IsOwnedBy(owner))
        {
            string before = c.OwnerId;
            db.ChangeTracker.Clear();
            await db.Database.ExecuteSqlAsync($"SELECT set_config('fbmcp.moves', 'on', true)", ct);
            await db.Conversations.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.OwnerId, owner), ct);
            await db.GiveTextsAsync(before, owner, Texts, id, ct);
            await tx.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
    }

    private async Task ReadAsync(string id, string owner, Guid house, CancellationToken ct)
    {
        await MoveAsync(id, owner, house, ct);
        DateTimeOffset began = time.GetUtcNow();
        bool complete = await db.Conversations.OwnedBy(owner).Where(c => c.Id == id).Select(c => c.Complete).FirstOrDefaultAsync(ct);
        ThreadInfo? info = await crud.ThreadAsync(id, ct);
        List<ThreadMessage> read = [];
        // The newest come first. It is all kept until the end, so what is known here never has a gap.
        for (int page = 1; info is not null; page++)
        {
            ThreadPage? next = await crud.MessagesAsync(id, page, ct);
            read.AddRange(next?.Messages ?? []);
            if (next is not { More: true } || (complete && await KnownAsync(id, next.Messages, ct)))
            {
                break;
            }
        }

        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        Conversation? c = await LockAsync(db, id, ct);
        if (c is not null && !await db.Conversations.OwnedBy(owner).AnyAsync(x => x.Id == id, ct))
        {
            // At the platform it belongs to another house now, of someone else. What is here was encrypted for the one before,
            // so it is kept anew from what was just read.
            db.Conversations.Remove(c);
            await db.SaveChangesAsync(ct);
            c = null;
        }
        if (info is null)
        {
            // The platform forgot it. What was said is kept, but there is nobody to write to.
            if (c is not null)
            {
                c.Closed = true;
                c.ReadAgainAt = null;
            }
        }
        else
        {
            if (c is null)
            {
                db.Conversations.Add(c = new Conversation { Id = id });
            }
            c.OwnerId = owner;
            c.HouseId = house;
            c.Platform = info.Platform;
            c.GuestName = info.GuestName ?? c.GuestName;
            c.Closed = info.Closed;
            c.Complete = true;
            c.ReadAt = began;
            await SaveAsync(c, read, began, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The conversation, for the one who changes it: reading and sending wait for each other.</summary>
    internal static Task<Conversation?> LockAsync(MessagesDbContext db, string id, CancellationToken ct) =>
        db.Conversations.FromSql($"SELECT * FROM conversations WHERE id = {id} FOR UPDATE").AsTracking().FirstOrDefaultAsync(ct);

    private async Task<bool> KnownAsync(string id, IReadOnlyList<ThreadMessage> page, CancellationToken ct)
    {
        string[] ids = [.. page.Select(m => m.Id).Distinct()];
        return await db.Messages.CountAsync(m => m.ConversationId == id && ids.Contains(m.ExternalId!), ct) == ids.Length;
    }

    private async Task SaveAsync(Conversation c, List<ThreadMessage> read, DateTimeOffset began, CancellationToken ct)
    {
        string[] ids = [.. read.Select(m => m.Id).Distinct()];
        Dictionary<string, Message> known = await db.Messages.Where(m => m.ConversationId == c.Id && ids.Contains(m.ExternalId!))
            .ToDictionaryAsync(m => m.ExternalId!, StringComparer.Ordinal, ct);
        // The owner's messages whose id at the platform is not known: they may be among those that were read.
        List<Message> open = await db.Messages.Where(m => m.ConversationId == c.Id && m.ExternalId == null).OrderBy(m => m.At).ToListAsync(ct);
        foreach (ThreadMessage r in read.DistinctBy(m => m.Id).Reverse())
        {
            if (!known.TryGetValue(r.Id, out Message? m))
            {
                m = r.From == MessageFrom.Owner ? open.Find(o => Same(o.Text?.Text, r.Text) && r.At >= o.At - Clocks) : null;
                if (m is not null)
                {
                    open.Remove(m);
                }
                else
                {
                    db.Messages.Add(m = new Message { Id = Guid.NewGuid(), ConversationId = c.Id });
                }
                m.ExternalId = r.Id;
                m.State = MessageState.Said;
                m.At = r.At;
            }
            m.From = r.From;
            m.Text = r.Text;
            m.SetFiles(r.Files);
            m.Inquiry = r.Inquiry is not null;
            m.CheckIn = r.Inquiry?.CheckIn;
            m.CheckOut = r.Inquiry?.CheckOut;
            m.Guests = r.Inquiry?.Guests;
            Count(c, m);
        }
        foreach (Message m in open)
        {
            if (m.State == MessageState.Sending && m.At < began - Lost)
            {
                m.State = MessageState.Unsure;
            }
            // The platform was asked after it had time to arrive, and does not have it.
            if (m.State == MessageState.Unsure && m.At < began - Arrival)
            {
                m.State = MessageState.NotSent;
            }
        }
        c.ReadAgainAt = open.Exists(m => m.State is MessageState.Sending or MessageState.Unsure) ? began + LookAgain : null;
        if (c.LastAt == default)
        {
            c.LastAt = began;
        }
    }

    /// <summary>Notes when each side last wrote.</summary>
    internal static void Count(Conversation c, Message m)
    {
        c.LastAt = m.At > c.LastAt ? m.At : c.LastAt;
        if (m.From == MessageFrom.Guest || m.Inquiry)
        {
            c.LastGuestAt = c.LastGuestAt > m.At ? c.LastGuestAt : m.At;
        }
        else if (m.From == MessageFrom.Owner)
        {
            c.LastOwnerAt = c.LastOwnerAt > m.At ? c.LastOwnerAt : m.At;
        }
    }

    /// <summary>The same words. A platform may change the spaces and line ends.</summary>
    internal static bool Same(string? a, string? b) => Words(a).SequenceEqual(Words(b), StringComparer.Ordinal);

    private static string[] Words(string? s) => (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    [LoggerMessage(1, LogLevel.Warning, "Conversation {Conversation} could not be read. It is tried again.")]
    private static partial void LogNotRead(ILogger log, Exception e, string conversation);
}

/// <summary>Reads what is new, every two seconds. Most rounds only ask fbmcp-crud's own list and find nothing.</summary>
internal sealed partial class ReaderWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReaderWorker> log) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool started = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait = Tick;
            try
            {
                await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                Reader reader = scope.ServiceProvider.GetRequiredService<Reader>();
                if (!started)
                {
                    await reader.StartAsync(stoppingToken);
                    started = true;
                }
                if (await reader.RunAsync(stoppingToken))
                {
                    continue;
                }
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                LogBroken(log, e);
                wait = AfterFailure;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "The guests' messages could not be read. It is tried again.")]
    private static partial void LogBroken(ILogger log, Exception e);
}
