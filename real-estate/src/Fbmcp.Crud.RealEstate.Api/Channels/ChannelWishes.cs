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
    private static readonly string[] Bookings = ["booking", "non_acked_booking", "ari"];
    private static readonly string[] Requests = ["reservation_request", "alteration_request", "inquiry", "accepted_reservation", "declined_reservation"];

    /// <summary>Everything about one house.</summary>
    public static async Task AskAsync(this RealEstateDbContext db, Guid house, DateTimeOffset now, CancellationToken ct)
    {
        await db.Channels.Where(c => c.HouseId == house)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.BookingsAskedAt, now).SetProperty(c => c.AccountsNextAt, now), ct);
        await db.AskRequestsAsync(now, ct);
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
        else if (Requests.Contains(name))
        {
            await db.AskRequestsAsync(now, ct);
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

    private static Task<int> AskRequestsAsync(this RealEstateDbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, now), ct);
}
