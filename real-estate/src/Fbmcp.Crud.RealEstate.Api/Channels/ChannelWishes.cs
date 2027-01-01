// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Notes what someone asked for: Channex's announcements and the owner's wish to look now. It is kept in the database,
/// because another running copy may be the one that reads.
/// </summary>
internal static class ChannelWishes
{
    private static readonly string[] Bookings = ["booking", "non_acked_booking"];
    private static readonly string[] Requests = ["reservation_request", "alteration_request", "inquiry", "accepted_reservation", "declined_reservation"];

    /// <summary>A request may reach Channex's list a little after it is announced or answered, so all are read again after this.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromMinutes(1);

    /// <summary>Everything about all houses. What was announced while the program did not run may be lost.</summary>
    public static Task AskAllAsync(this RealEstateDbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.BookingsAskedAt, now).SetProperty(p => p.AccountsNextAt, now)
            .SetProperty(p => p.RequestsNextAt, now).SetProperty(p => p.ReviewsNextAt, now), ct);

    /// <summary>Everything about one house.</summary>
    public static async Task AskAsync(this RealEstateDbContext db, Guid house, DateTimeOffset now, CancellationToken ct)
    {
        await db.Channels.Where(c => c.HouseId == house)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.BookingsAskedAt, now).SetProperty(c => c.AccountsNextAt, now)
                .SetProperty(c => c.MessagesNextAt, c => c.MessagesNextAt == null ? null : now), ct);
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, now), ct);
    }

    /// <summary>What a message of Channex is about. One that cannot be read asks for all bookings.</summary>
    public static async Task AnnouncedAsync(this RealEstateDbContext db, JsonElement message, DateTimeOffset now, CancellationToken ct)
    {
        string name = PlatformBooking.Text(message, "event") ?? "";
        string? property = PlatformBooking.Text(message, "property_id")
                           ?? (message.ValueKind == JsonValueKind.Object ? PlatformBooking.Text(PlatformBooking.Object(message, "payload"), "property_id") : null);
        IQueryable<ChannelLink> house = db.Channels.Where(c => c.PropertyId == property);
        if (name == "review")
        {
            // It can be an old one of a house that was just linked, but then all of that house's are read anyway.
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsNextAt, now), ct);
        }
        else if (name == "updated_review")
        {
            // The newest ones do not tell which older one changed.
            await house.Where(c => c.ReviewsNextAt != null).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, now), ct);
        }
        else if (name is "message" or "message_thread_booking_assigned")
        {
            await db.MessageAnnouncedAsync(message, house, now, ct);
        }
        else if (Requests.Contains(name))
        {
            if (name == "inquiry")
            {
                // It is also the first message of a conversation.
                await db.MessageAnnouncedAsync(message, house, now, ct);
            }
            await db.RequestsChangedAsync(now, ct);
        }
        else if (name.Contains("channel", StringComparison.Ordinal) || name.StartsWith("disconnect", StringComparison.Ordinal))
        {
            await house.ExecuteUpdateAsync(u => u.SetProperty(c => c.AccountsNextAt, now), ct);
        }
        else if (name.Length > 0 && !Array.Exists(Bookings, b => name.StartsWith(b, StringComparison.Ordinal)))
        {
            // Nothing here depends on it.
        }
        else if (property is null || await house.ExecuteUpdateAsync(u => u.SetProperty(c => c.BookingsAskedAt, now), ct) == 0)
        {
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.BookingsAskedAt, now), ct);
        }
    }

    /// <summary>Notes that a conversation changed. When Channex does not say which one, all of the house are looked through.</summary>
    private static async Task MessageAnnouncedAsync(this RealEstateDbContext db, JsonElement message, IQueryable<ChannelLink> house, DateTimeOffset now, CancellationToken ct)
    {
        JsonElement about = PlatformBooking.Object(message, "payload");
        if (PlatformBooking.Text(about, "message_thread_id") is { Length: <= 64 } thread
            && await house.Select(c => (Guid?)c.HouseId).FirstOrDefaultAsync(ct) is { } id)
        {
            await db.ThreadChangedAsync(thread, id, PlatformBooking.Cut(PlatformBooking.Text(about, "booking_id"), 100), null, ct);
            return;
        }
        await house.Where(c => c.MessagesNextAt != null).ExecuteUpdateAsync(u => u.SetProperty(c => c.MessagesNextAt, now), ct);
    }

    /// <summary>Something in the conversation is new, so fbmcp-messages reads it.</summary>
    /// <param name="booking">Null: not known, so what is known stays.</param>
    /// <param name="seen">How it looks in Channex's list; null: it was announced, not listed.</param>
    public static Task<int> ThreadChangedAsync(this RealEstateDbContext db, string thread, Guid house, string? booking, string? seen, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO message_threads AS t (id, house_id, booking_external_id, seen, version, taken_version, gone, attempts)
             -- A conversation of a guest who was deleted is not taken in again.
             VALUES ({thread}, {house}, {booking}, {seen}, 1, 0, EXISTS (SELECT 1 FROM bookings b WHERE b.external_id = {booking} AND b.forgotten_at IS NOT NULL), 0)
             ON CONFLICT (id) DO UPDATE SET
                 booking_external_id = COALESCE(excluded.booking_external_id, t.booking_external_id),
                 seen = COALESCE(excluded.seen, t.seen), version = t.version + 1, attempts = 0, retry_at = NULL,
                 gone = excluded.gone
             WHERE t.house_id = excluded.house_id AND NOT t.gone
             """, ct);

    /// <summary>A guest asked, or was answered: the newest are read now and all of them a little later.</summary>
    public static Task<int> RequestsChangedAsync(this RealEstateDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        DateTimeOffset all = now + Settled;
        // One that is due soon is not put off, or many announcements would put it off for ever.
        return db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, now)
            .SetProperty(p => p.RequestsFullAt, p => p.RequestsFullAt > now ? p.RequestsFullAt : all), ct);
    }
}
