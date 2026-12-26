// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>Guests who wait for the owner's answer. Only Airbnb asks; Booking.com books at once.</summary>
internal sealed class ChannelRequests(RealEstateDbContext db, ChannexClient channex, TimeProvider time)
{
    /// <summary>How long Airbnb waits for an answer to a request to book or an inquiry.</summary>
    public static readonly TimeSpan AnswerTime = TimeSpan.FromHours(24);

    /// <summary>The newest 300 of a kind: far more than can wait at one time.</summary>
    private const int Pages = 3;

    private static readonly (string Event, ChannelRequestKind Kind)[] Kinds =
        [("reservation_request", ChannelRequestKind.Booking), ("alteration_request", ChannelRequestKind.Change), ("inquiry", ChannelRequestKind.Inquiry)];

    public async Task ReadAsync(CancellationToken ct)
    {
        Dictionary<string, Guid> houses = [];
        if (await db.ChannelAccounts.AnyAsync(a => a.Active && a.Platform == "Airbnb", ct))
        {
            houses = await db.Channels.AsNoTracking().Where(c => c.PropertyId != null)
                .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        }
        DateTimeOffset oldest = time.GetUtcNow() - AnswerTime;
        Dictionary<string, ChannelRequest> waiting = new(StringComparer.Ordinal);
        foreach ((string name, ChannelRequestKind kind) in houses.Count > 0 ? Kinds : [])
        {
            foreach (JsonElement item in await channex.ListAsync($"live_feed?filter[event]={name}&order[inserted_at]=desc", Pages, ct))
            {
                if (Read(item, kind, houses) is { } r && (kind == ChannelRequestKind.Change || r.MadeAt > oldest))
                {
                    waiting[r.Id] = r;
                }
            }
        }
        foreach (ChannelRequest old in await db.ChannelRequests.ToListAsync(ct))
        {
            if (waiting.Remove(old.Id, out ChannelRequest? now))
            {
                db.Entry(old).CurrentValues.SetValues(now);
            }
            else
            {
                db.ChannelRequests.Remove(old);
            }
        }
        db.ChannelRequests.AddRange(waiting.Values);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>How Channex wants the answer to each kind of request.</summary>
    public static JsonObject Resolution(ChannelRequestKind kind, ChannelAnswerInput a) => kind switch
    {
        ChannelRequestKind.Change => new JsonObject { ["accept"] = a.Accept ? "accept" : "decline" },
        // The dates are kept from other guests while this one decides.
        ChannelRequestKind.Inquiry => new JsonObject { ["type"] = "preapproval", ["block_instant_booking"] = true },
        _ when a.Accept => new JsonObject { ["accept"] = true },
        _ => new JsonObject
        {
            ["accept"] = false,
            ["reason"] = a.Reason switch
            {
                DeclineReason.DatesNotAvailable => "dates_not_available",
                DeclineReason.NotAGoodFit => "not_a_good_fit",
                DeclineReason.WaitingForBetterReservation => "waiting_for_better_reservation",
                _ => "not_comfortable",
            },
            ["decline_message_to_guest"] = a.Message?.Trim() ?? "",
        },
    };

    /// <summary>Null: it is answered, or for a house that is not here.</summary>
    private static ChannelRequest? Read(JsonElement item, ChannelRequestKind kind, Dictionary<string, Guid> houses)
    {
        JsonElement a = PlatformBooking.Object(item, "attributes");
        JsonElement p = PlatformBooking.Object(a, "payload");
        if (PlatformBooking.Text(item, "id") is not { } id || PlatformBooking.Text(a, "property_id") is not { } property
            || !houses.TryGetValue(property, out Guid house) || PlatformBooking.Time(a) is not { } at
            || (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("resolved", out JsonElement done) && done.ValueKind == JsonValueKind.True))
        {
            return null;
        }
        // What cannot be read stays empty: the owner must hear of the guest anyway.
        var r = new ChannelRequest { Id = id, HouseId = house, Kind = kind, MadeAt = at };
        if (kind == ChannelRequestKind.Inquiry)
        {
            JsonElement d = PlatformBooking.Object(p, "booking_details");
            r.GuestName = PlatformBooking.Cut(PlatformBooking.Text(d, "guest_name"), 200) ?? "A guest";
            r.CheckIn = Day(d, "checkin_date");
            r.CheckOut = PlatformBooking.Count(d, "nights") is > 0 and var nights ? r.CheckIn?.AddDays(nights) : null;
            r.Currency = Currency(d);
            return r;
        }
        JsonElement b = PlatformBooking.Object(p, "bms");
        JsonElement guest = PlatformBooking.Object(b, "customer"), people = PlatformBooking.Object(b, "occupancy");
        int guests = PlatformBooking.Count(people, "adults") + PlatformBooking.Count(people, "children") + PlatformBooking.Count(people, "infants");
        r.GuestName = PlatformBooking.Cut($"{PlatformBooking.Text(guest, "name")} {PlatformBooking.Text(guest, "surname")}".Trim(), 200) ?? "A guest";
        r.CheckIn = Day(b, "arrival_date");
        r.CheckOut = Day(b, "departure_date");
        r.Guests = guests > 0 ? guests : null;
        r.Amount = decimal.TryParse(PlatformBooking.Text(b, "amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount)
                   && amount is > 0m and < 1_000_000_000m ? amount : null;
        r.Currency = Currency(b);
        r.BookingId = PlatformBooking.Cut(PlatformBooking.Text(b, "booking_id"), 64);
        return r;
    }

    private static string? Currency(JsonElement e) => PlatformBooking.Text(e, "currency") is { Length: 3 } c ? c.ToUpperInvariant() : null;

    private static DateOnly? Day(JsonElement e, string name) =>
        DateOnly.TryParseExact(PlatformBooking.Text(e, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;
}
