// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Messages;

/// <summary>
/// What a signed-in owner does with the conversations about their houses. Whatever is sent, and every file, goes through
/// here, so no program can write to a guest by itself.
/// </summary>
internal sealed partial class MessageService(
    RealEstateDbContext db, HouseAccess access, ChannexClient channex, IHttpClientFactory files, ChannexOptions options, TimeProvider time,
    ILogger<ChannelMessages> log)
{
    public const int MaxText = 10_000;
    private const int MaxThreads = 200;
    private const long MaxFile = 50 * 1024 * 1024;

    private static readonly string[] Shown = ["image/jpeg", "image/png", "image/gif", "image/webp", "application/pdf"];

    /// <summary>Whether guests' messages are passed on in this installation.</summary>
    public MessagesStatusDto Status() => new(options is { Enabled: true, Messages: true });

    /// <summary>The ids under which the user owns houses with others. Their conversations belong to these.</summary>
    public Task<List<string>> OwnersAsync(Caller caller, CancellationToken ct) => db.OwnersWith(caller).OrderBy(o => o).ToListAsync(ct);

    /// <summary>What these conversations of the user's are about. Those of others are left out.</summary>
    public async Task<Outcome<List<ThreadStayDto>>> StaysAsync(Caller caller, string[]? id, Guid? bookingId, CancellationToken ct)
    {
        string[] ids = id ?? [];
        if (ids.Length > MaxThreads)
        {
            return new Checks().Add("id", $"At most {MaxThreads}.");
        }
        IQueryable<House> mine = access.Houses(caller, HouseAction.ReadMessages);
        var rows = await (
            from t in db.MessageThreads.AsNoTracking()
            join h in mine on t.HouseId equals h.Id
            from b in db.Bookings.Where(b => b.HouseId == h.Id && b.ExternalId != null && b.ExternalId == t.BookingExternalId).DefaultIfEmpty()
            where !t.Gone && (bookingId == null ? ids.Contains(t.Id) : b!.Id == bookingId)
            orderby t.Id
            select new { t.Id, HouseId = h.Id, h.Name, Booking = b }).ToListAsync(ct);
        return rows.Select(r => new ThreadStayDto(r.Id, r.HouseId, r.Name,
            r.Booking is { } b ? new ThreadBookingDto(b.Id, b.Guest, b.CheckIn, b.CheckOut, b.Status) : null)).ToList();
    }

    /// <summary>The owner wants to know whether anything is new. All their houses are looked through soon.</summary>
    public async Task CheckAsync(Caller caller, CancellationToken ct)
    {
        IQueryable<House> mine = access.Houses(caller, HouseAction.ReadMessages);
        DateTimeOffset now = time.GetUtcNow();
        await db.Channels.Where(c => mine.Any(h => h.Id == c.HouseId) && c.MessagesNextAt > now).ExecuteUpdateAsync(u => u.SetProperty(c => c.MessagesNextAt, now), ct);
    }

    /// <summary>Sends exactly this text, once. It is never tried again from here.</summary>
    public async Task<Outcome<WriteResult>> WriteAsync(Caller caller, string id, WriteInput body, CancellationToken ct)
    {
        Checks checks = new Checks().Required("text", body.Text, MaxText);
        if (!checks.Ok)
        {
            return checks;
        }
        if (options is not { Enabled: true, Messages: true } || !await Owned(caller, HouseAction.WriteMessages, id).AnyAsync(ct))
        {
            return Outcome.Missing;
        }
        try
        {
            // Not broken off when the caller goes away: then nobody would know whether it went out.
            string? sent = await channex.WriteAsync(id, body.Text.Trim(), CancellationToken.None);
            return new WriteResult(WriteOutcome.Sent, sent, null);
        }
        catch (ChannexException e)
        {
            LogNotSent(log, e, id);
            return e switch
            {
                { Down: true } => new WriteResult(WriteOutcome.Unknown, null, null),
                { NotSent: true } or { Status: HttpStatusCode.TooManyRequests } => new WriteResult(WriteOutcome.NotSent, null, "Too many messages are on their way at this moment. Try again in a minute."),
                { Status: HttpStatusCode.UnprocessableEntity } => new WriteResult(WriteOutcome.NotSent, null, "The booking platform did not accept this message."),
                _ => new WriteResult(WriteOutcome.NotSent, null, "The booking platform takes no messages in this conversation."),
            };
        }
    }

    /// <summary>A file that came with a message.</summary>
    public async Task<Outcome<ThreadFile>> FileAsync(Caller caller, string id, string? path, CancellationToken ct)
    {
        if (!await Owned(caller, HouseAction.ReadMessages, id).AnyAsync(ct))
        {
            return Outcome.Missing;
        }
        // The call to Channex carries the key, so the path may name nothing else there.
        string file = path?.TrimStart('/') ?? "";
        file = file.StartsWith("api/v1/", StringComparison.Ordinal) ? file["api/v1/".Length..] : file;
        if (!file.StartsWith("attachments/", StringComparison.Ordinal) || file.Contains("..", StringComparison.Ordinal)
            || !file.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.'))
        {
            LogNoFile(log, id);
            return Outcome.Missing;
        }
        HttpResponseMessage? answer = null;
        try
        {
            answer = await channex.AttachmentAsync(file, ct);
            if (answer.Headers.Location is { } at)
            {
                if (!at.IsAbsoluteUri || at.Scheme != Uri.UriSchemeHttps)
                {
                    LogNoFile(log, id);
                    return Outcome.Missing;
                }
                answer.Dispose();
                answer = await files.CreateClient(ChannelSetup.FilesClient).GetAsync(at, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!answer.IsSuccessStatusCode)
                {
                    return Outcome.Missing;
                }
            }
            string? type = answer.Content.Headers.ContentType?.MediaType;
            // Anything a browser could run is only ever saved.
            var found = new ThreadFile(answer, Shown.Contains(type) ? type! : "application/octet-stream", answer.Content.Headers.ContentLength > MaxFile);
            answer = null;
            return found;
        }
        catch (HttpRequestException)
        {
            LogNoFile(log, id);
            return Outcome.Missing;
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return Outcome.Missing;
        }
        catch (ChannexException e)
        {
            LogNotRead(log, e, id);
            return Outcome.Unavailable("The booking platforms cannot be asked now.");
        }
        finally
        {
            answer?.Dispose();
        }
    }

    private IQueryable<MessageThread> Owned(Caller caller, HouseAction action, string id)
    {
        IQueryable<House> mine = access.Houses(caller, action);
        return db.MessageThreads.Where(t => t.Id == id && !t.Gone && mine.Any(h => h.Id == t.HouseId));
    }

    [LoggerMessage(1, LogLevel.Warning, "Conversation {Thread} could not be read.")]
    private static partial void LogNotRead(ILogger log, Exception e, string thread);

    [LoggerMessage(2, LogLevel.Warning, "A message in conversation {Thread} was not sent, or it is not known whether it was.")]
    private static partial void LogNotSent(ILogger log, Exception e, string thread);

    [LoggerMessage(3, LogLevel.Warning, "A file of conversation {Thread} is not where Channex keeps its attachments, or could not be fetched.")]
    private static partial void LogNoFile(ILogger log, string thread);
}

/// <summary>A file of a message, still on its way.</summary>
/// <param name="Answer">What brings it. Whoever takes the file disposes of it.</param>
/// <param name="TooBig">It says that it is larger than a file may be.</param>
internal sealed record ThreadFile(HttpResponseMessage Answer, string Type, bool TooBig);
