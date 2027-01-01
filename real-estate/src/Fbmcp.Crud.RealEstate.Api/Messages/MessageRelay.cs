// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Text.Json;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Messages;

/// <summary>
/// What fbmcp-messages asks for itself, for no user: which conversations have news, and what was said in them. It reaches
/// every owner's conversations, so it only reads.
/// </summary>
internal sealed partial class MessageRelay(RealEstateDbContext db, ChannexClient channex, TimeProvider time, ILogger<ChannelMessages> log)
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(6);

    /// <summary>The conversations that changed since they were taken.</summary>
    public Task<List<ThreadNews>> NewsAsync(int? take, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        int n = Math.Clamp(take ?? 20, 1, 100);
        return db.MessageThreads.AsNoTracking()
            .Where(t => t.Version > t.TakenVersion && (t.RetryAt == null || t.RetryAt <= now))
            .OrderBy(t => t.RetryAt != null).ThenBy(t => t.RetryAt).ThenBy(t => t.Id).Take(n)
            .Select(t => new ThreadNews(t.Id, t.Version, t.Gone, db.Houses.Where(h => h.Id == t.HouseId).Select(h => h.OwnerId).FirstOrDefault(), t.HouseId))
            .ToListAsync(ct);
    }

    /// <summary>fbmcp-messages has lost what it knew, so it is told everything again.</summary>
    public Task AgainAsync(CancellationToken ct) =>
        db.MessageThreads.Where(t => !t.Gone).ExecuteUpdateAsync(u => u.SetProperty(t => t.TakenVersion, 0L), ct);

    public async Task TakenAsync(string id, ThreadTaken body, CancellationToken ct)
    {
        IQueryable<MessageThread> row = db.MessageThreads.Where(t => t.Id == id && t.TakenVersion < body.Version);
        if (body.Ok)
        {
            await row.ExecuteUpdateAsync(u => u.SetProperty(t => t.TakenVersion, body.Version)
                .SetProperty(t => t.Attempts, 0).SetProperty(t => t.RetryAt, (DateTimeOffset?)null), ct);
        }
        else if (await row.AsNoTracking().FirstOrDefaultAsync(ct) is { } t)
        {
            TimeSpan wait = TimeSpan.FromSeconds(30) * Math.Pow(2, Math.Min(t.Attempts, 12));
            DateTimeOffset at = time.GetUtcNow() + (wait < LongestWait ? wait : LongestWait);
            // A change that came meanwhile is read at once.
            await row.Where(x => x.Version == body.Version)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Attempts, x => x.Attempts + 1).SetProperty(x => x.RetryAt, at), ct);
        }
    }

    public async Task<Outcome<ThreadDto>> ReadAsync(string id, CancellationToken ct)
    {
        if (await db.MessageThreads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && !t.Gone, ct) is not { } known)
        {
            return Outcome.Missing;
        }
        try
        {
            JsonElement data = PlatformBooking.Object(await channex.ThreadAsync(id, ct), "data"), a = PlatformBooking.Object(data, "attributes");
            if (PlatformBooking.Cut(PlatformBooking.Related(data, "booking"), 100) is { } booking && booking != known.BookingExternalId)
            {
                await db.MessageThreads.Where(t => t.Id == id && !t.Gone).ExecuteUpdateAsync(u => u.SetProperty(t => t.BookingExternalId, booking), ct);
            }
            return new ThreadDto(id, PlatformBooking.Cut(PlatformBooking.Text(a, "title"), 200),
                ChannelReviews.Platform(PlatformBooking.Text(a, "provider")),
                a.ValueKind == JsonValueKind.Object && a.TryGetProperty("is_closed", out JsonElement c) && c.ValueKind == JsonValueKind.True);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return Outcome.Missing;
        }
        catch (ChannexException e)
        {
            return Unavailable(e, id);
        }
    }

    public async Task<Outcome<ThreadPage>> MessagesAsync(string id, int? page, CancellationToken ct)
    {
        if (!await db.MessageThreads.AnyAsync(t => t.Id == id && !t.Gone, ct))
        {
            return Outcome.Missing;
        }
        try
        {
            IReadOnlyList<JsonElement> items = await channex.MessagesAsync(id, Math.Max(1, page ?? 1), ct);
            DateTimeOffset now = time.GetUtcNow();
            return new ThreadPage([.. items.Select(i => Message(i, now)).OfType<ThreadMessageDto>()], items.Count >= ChannexClient.FeedPage);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return Outcome.Missing;
        }
        catch (ChannexException e)
        {
            return Unavailable(e, id);
        }
    }

    private static ThreadMessageDto? Message(JsonElement item, DateTimeOffset now)
    {
        if (PlatformBooking.Text(item, "id") is not { Length: <= 64 } id)
        {
            return null;
        }
        JsonElement a = PlatformBooking.Object(item, "attributes");
        MessageFrom from = PlatformBooking.Text(a, "sender") switch { "guest" => MessageFrom.Guest, "property" => MessageFrom.Owner, _ => MessageFrom.Platform };
        string? text = PlatformBooking.Cut(PlatformBooking.Text(a, "message"), 20_000);
        InquiryDto? inquiry = null;
        if (from == MessageFrom.Platform && text == "inquiry")
        {
            JsonElement asked = PlatformBooking.Object(PlatformBooking.Object(a, "meta"), "booking_details");
            inquiry = new InquiryDto(Day(asked, "checkin_date"), Day(asked, "checkout_date"), PlatformBooking.Count(asked, "number_of_guests") is > 0 and var n ? n : null);
            text = null;
        }
        List<string> files = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("attachments", out JsonElement all) && all.ValueKind == JsonValueKind.Array
            ? [.. all.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!).Where(f => f.Length is > 0 and <= 500).Take(50)]
            : [];
        return new ThreadMessageDto(id, from, text, PlatformBooking.Time(a) ?? now, files, inquiry);
    }

    private static DateOnly? Day(JsonElement e, string name) =>
        DateOnly.TryParseExact(PlatformBooking.Text(e, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;

    /// <summary>
    /// What the owner wrote for guests about the house of a conversation. The facts for booked guests, such as a door code,
    /// leave this service only while this guest has a confirmed stay that is not over.
    /// </summary>
    public async Task<Outcome<ThreadHouseDto>> HouseAsync(string id, CancellationToken ct)
    {
        var t = await (
            from x in db.MessageThreads.AsNoTracking()
            join h in db.Houses on x.HouseId equals h.Id
            from b in db.Bookings.Where(b => b.HouseId == h.Id && b.ExternalId != null && b.ExternalId == x.BookingExternalId).DefaultIfEmpty()
            where x.Id == id && !x.Gone
            select new { h.Id, h.TimeZone, Booking = b }).FirstOrDefaultAsync(ct);
        if (t is null)
        {
            return Outcome.Missing;
        }
        TimeZoneInfo zone = t.TimeZone is { } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out TimeZoneInfo? z) ? z : TimeZoneInfo.Utc;
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
        bool booked = t.Booking is { Status: BookingStatus.Confirmed } stay && stay.CheckOut >= today;
        List<HouseFact> facts = await db.Facts.AsNoTracking().Where(f => f.HouseId == t.Id && (booked || f.Audience == FactAudience.Anyone))
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id).ToListAsync(ct);
        return new ThreadHouseDto(booked, today, t.Booking is { } s ? new ThreadHouseStay(s.CheckIn, s.CheckOut, s.Guests, s.Status) : null,
            [.. facts.Select(f => new ThreadFact(f.Text.Text, f.Question?.Text, f.Caveat?.Text))]);
    }

    private Failed Unavailable(ChannexException e, string thread)
    {
        LogNotRead(log, e, thread);
        return Outcome.Unavailable("The booking platforms cannot be asked now.");
    }

    [LoggerMessage(1, LogLevel.Warning, "Conversation {Thread} could not be read.")]
    private static partial void LogNotRead(ILogger log, Exception e, string thread);
}
