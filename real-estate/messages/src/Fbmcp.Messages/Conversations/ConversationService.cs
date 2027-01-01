// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Data;
using Fbmcp.Messages.Drafts;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Messages.Conversations;

/// <summary>The guests' conversations of the signed-in owner. Another owner's do not exist for them.</summary>
internal sealed partial class ConversationService(
    MessagesDbContext db, DatabaseSession session, CrudClient crud, Writer writer, AiOptions ai, AiChoices<MessagesDbContext> choice, TimeProvider time, ILogger<Reader> log)
{
    public const int MaxText = 10_000;
    private const int DefaultSize = 50;
    private const int MaxSize = 200;
    private const int MaxMessages = 1000;

    /// <summary>How old what is shown may be before opening it reads the conversation again.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    public async Task<Outcome<PageOf<ConversationDto>>> ListAsync(
        Caller caller, bool? waiting, Guid? houseId, Guid? bookingId, int? page, int? pageSize, CancellationToken ct)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > MaxSize)
        {
            return new Checks().Add("page", $"From page 1, with 1 to {MaxSize} on each.");
        }
        IQueryable<Conversation> q = Owned(caller).AsNoTracking().Where(c => houseId == null || c.HouseId == houseId);
        if (bookingId is { } booking)
        {
            try
            {
                string[] ids = [.. (await crud.OfBookingAsync(booking, ct)).Select(s => s.ThreadId)];
                q = q.Where(c => ids.Contains(c.Id));
            }
            catch (Exception e) when (Unreachable(e, ct))
            {
                LogNoCrud(log, e);
                return Outcome.Unavailable("The stay cannot be looked up now. Try again in a minute.");
            }
        }
        if (waiting == true)
        {
            q = Waiting(q);
        }
        int size = pageSize ?? DefaultSize;
        List<Conversation> rows = await q.OrderByDescending(c => c.LastAt).ThenBy(c => c.Id).Skip(((page ?? 1) - 1) * size).Take(size).ToListAsync(ct);
        return new PageOf<ConversationDto>(await Dtos(rows, ct), await q.CountAsync(ct));
    }

    public async Task<MessagesSummary> SummaryAsync(Caller caller, CancellationToken ct)
    {
        bool? on = null;
        try
        {
            on = await crud.OnAsync(ct);
        }
        catch (Exception e) when (Unreachable(e, ct))
        {
            LogNoCrud(log, e);
        }
        return new MessagesSummary(on, await Waiting(Owned(caller)).CountAsync(ct),
            await Waiting(Owned(caller)).CountAsync(c => c.Urgent, ct), await Owned(caller).CountAsync(ct));
    }

    public async Task<Outcome<Done>> CheckAsync(CancellationToken ct)
    {
        try
        {
            await crud.CheckAsync(ct);
            return Outcome.Done;
        }
        catch (Exception e) when (Unreachable(e, ct))
        {
            LogNoCrud(log, e);
            return Outcome.Unavailable("The booking platforms cannot be asked now. Try again in a minute.");
        }
    }

    public async Task<Outcome<ConversationDetail>> GetAsync(Caller caller, string id, int? count, CancellationToken ct)
    {
        if (count is < 1 or > MaxMessages)
        {
            return new Checks().Add("count", $"Between 1 and {MaxMessages}.");
        }
        if (await Owned(caller, id).AsNoTracking().FirstOrDefaultAsync(ct) is not { } c)
        {
            return Outcome.Missing;
        }
        IQueryable<Message> all = db.Messages.AsNoTracking().Where(m => m.ConversationId == id);
        List<Message> rows = await all.OrderByDescending(m => m.At).ThenByDescending(m => m.Id).Take(count ?? 100).ToListAsync(ct);
        rows.Reverse();
        return new ConversationDetail((await Dtos([c], ct))[0], [.. rows.Select(Dto)], await all.CountAsync(ct),
            ai.Enabled && IsWaiting(c) && c.LastGuestAt >= time.GetUtcNow() - DraftWork.For && await choice.IsOnAsync(ct) ? await DraftOf(c, ct) : null);
    }

    /// <summary>The draft, as long as what it was written from is still so.</summary>
    private async Task<DraftDto?> DraftOf(Conversation c, CancellationToken ct)
    {
        var writing = new DraftDto(DraftStatus.Writing, null, null, [], []);
        if (c.DraftFor != c.LastGuestAt || c.DraftState == DraftState.Writing)
        {
            return writing;
        }
        if (c.DraftState is not (DraftState.Ready or DraftState.Yours) || c.Draft is null || JsonSerializer.Deserialize<Draft>(c.Draft.Text, CrudHost.Json) is not { } d)
        {
            return null;
        }
        try
        {
            if (await crud.HouseAsync(c.Id, ct) is not { } house)
            {
                return null;
            }
            if (DraftWork.Basis(house, await db.OwnerKeyAsync(c.OwnerId, ct)) != c.DraftBasis)
            {
                // The owner changed a fact, or the guest booked or cancelled: it is written again.
                await db.Conversations.Where(x => x.Id == c.Id && x.DraftBasis == c.DraftBasis).ExecuteUpdateAsync(u => u.SetProperty(x => x.DraftFor, (DateTimeOffset?)null), ct);
                return writing;
            }
        }
        catch (Exception e) when (Unreachable(e, ct))
        {
            LogNoCrud(log, e);
            return null;
        }
        return new DraftDto(d.Text is null ? DraftStatus.Yours : DraftStatus.Ready, d.Text, d.English, d.Questions, d.Warnings);
    }

    public async Task<Outcome<Done>> OpenedAsync(Caller caller, string id, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), old = now - Fresh;
        return await Owned(caller, id).ExecuteUpdateAsync(u => u.SetProperty(c => c.SeenAt, now)
            .SetProperty(c => c.ReadAgainAt, c => (c.ReadAt == null || c.ReadAt < old) && (c.ReadAgainAt == null || c.ReadAgainAt > now) ? now : c.ReadAgainAt), ct) == 0
            ? Outcome.Missing
            : Outcome.Done;
    }

    public async Task<Outcome<Done>> DoneAsync(Caller caller, string id, CancellationToken ct) =>
        // The time of that message, not of now: one that arrives at this moment is not covered.
        await Owned(caller, id).ExecuteUpdateAsync(u => u.SetProperty(c => c.DoneAt, c => c.LastGuestAt), ct) == 0
            ? Outcome.Missing
            : Outcome.Done;

    public async Task<Outcome<MessageDto>> WriteAsync(Caller caller, string id, MessageInput body, CancellationToken ct)
    {
        string text = body.Text?.Trim() ?? "";
        if (body.Id == Guid.Empty)
        {
            return new Checks().Add("id", "Required.");
        }
        if (text.Length is 0 or > MaxText || text.Contains('\0', StringComparison.Ordinal))
        {
            return new Checks().Add("text", text.Length == 0 ? "Required." : $"At most {MaxText} characters.");
        }
        if (!await Owned(caller, id).AnyAsync(ct))
        {
            return Outcome.Missing;
        }
        // From here on it is not broken off when the browser goes away.
        if (await writer.WriteAsync(id, body.Id, text) is { } why)
        {
            return Outcome.Refused(why);
        }
        return await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == body.Id && m.ConversationId == id, CancellationToken.None) is { } m
            ? Dto(m)
            : Outcome.Missing;
    }

    /// <summary>A file of a message. It is still on its way: whoever takes it disposes of it.</summary>
    public async Task<Outcome<HttpResponseMessage>> FileAsync(Caller caller, string id, Guid messageId, int number, CancellationToken ct)
    {
        Message? message = await Owned(caller, id).SelectMany(c => c.Messages).AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, ct);
        IReadOnlyList<string>? files = message?.FileList();
        if (files is null || number < 0 || number >= files.Count)
        {
            return Outcome.Missing;
        }
        try
        {
            HttpResponseMessage r = await crud.FileAsync(id, files[number], ct);
            if (r.IsSuccessStatusCode)
            {
                return r;
            }
            r.Dispose();
            return r.StatusCode == HttpStatusCode.NotFound ? Outcome.Missing : Outcome.Unavailable("The file cannot be fetched now.");
        }
        catch (Exception e) when (Unreachable(e, ct))
        {
            LogNoCrud(log, e);
            return Outcome.Unavailable("The file cannot be fetched now.");
        }
    }

    /// <summary>Their own, and those of houses that they own with others.</summary>
    private IQueryable<Conversation> Owned(Caller caller) => db.Conversations.OwnedBy(caller.Id, session.Together);

    private IQueryable<Conversation> Owned(Caller caller, string id) => Owned(caller).Where(c => c.Id == id);

    private static IQueryable<Conversation> Waiting(IQueryable<Conversation> q) => q.Where(c => !c.Closed && c.LastGuestAt != null
        && (c.LastOwnerAt == null || c.LastOwnerAt < c.LastGuestAt) && (c.DoneAt == null || c.DoneAt < c.LastGuestAt));

    private static bool IsWaiting(Conversation c) => !c.Closed && c.LastGuestAt is { } at && !(c.LastOwnerAt >= at) && !(c.DoneAt >= at);

    private static bool Unreachable(Exception e, CancellationToken ct) =>
        e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested);

    private async Task<List<ConversationDto>> Dtos(List<Conversation> rows, CancellationToken ct)
    {
        List<string> ids = [.. rows.Select(c => c.Id)];
        Dictionary<string, Message> last = await db.Conversations.Where(c => ids.Contains(c.Id))
            .Select(c => c.Messages.OrderByDescending(m => m.At).ThenByDescending(m => m.Id).First()).AsNoTracking().Where(m => m != null)
            .ToDictionaryAsync(m => m.ConversationId, StringComparer.Ordinal, ct);
        Dictionary<string, ThreadStay> stays = [];
        try
        {
            stays = (await crud.StaysAsync(ids, ct)).ToDictionary(s => s.ThreadId, StringComparer.Ordinal);
        }
        catch (Exception e) when (Unreachable(e, ct))
        {
            // What was said can still be read.
            LogNoCrud(log, e);
        }
        return [.. rows.Select(c =>
        {
            ThreadStay? stay = stays.GetValueOrDefault(c.Id);
            return new ConversationDto(c.Id, c.HouseId, stay?.HouseName, stay?.Booking, c.Platform, stay?.Booking?.GuestName ?? c.GuestName?.Text,
                IsWaiting(c), c.LastGuestAt is { } at && !(c.SeenAt >= at), c.Urgent && IsWaiting(c), c.Closed, c.LastAt, last.TryGetValue(c.Id, out Message? m) ? Dto(m) : null);
        })];
    }

    private static MessageDto Dto(Message m) => new(m.Id, m.From, m.State, m.Text?.Text, m.At, m.FileList().Count,
        m.Inquiry ? new MessageInquiry(m.CheckIn, m.CheckOut, m.Guests) : null);

    [LoggerMessage(1, LogLevel.Warning, "fbmcp-crud could not be asked.")]
    private static partial void LogNoCrud(ILogger log, Exception e);
}
