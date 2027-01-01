// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Guests who wait for the owner's answer. Only Airbnb asks; Booking.com books at once. They are read when
/// Channex announces something, when an Airbnb account is linked, and once a day. When all were just read, only the newest
/// are, and all again a little later: how soon depends on how many there are.
/// </summary>
internal sealed partial class ChannelRequests(RealEstateDbContext db, ChannexClient channex, TimeProvider time, ILogger<ChannelRequests> log)
{
    /// <summary>How long Airbnb waits for an answer to a request to book or an inquiry.</summary>
    public static readonly TimeSpan AnswerTime = TimeSpan.FromHours(24);

    /// <summary>Channex forgets a request after a month.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(32);

    /// <summary>Read twice, in case a request reaches the list late.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10);

    /// <summary>After a reading that broke off, and the least time between two readings of all.</summary>
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PerPage = TimeSpan.FromSeconds(10);

    private static readonly (string Event, ChannelRequestKind Kind)[] Kinds =
        [("reservation_request", ChannelRequestKind.Booking), ("alteration_request", ChannelRequestKind.Change), ("inquiry", ChannelRequestKind.Inquiry)];

    /// <summary>Reads what is due.</summary>
    public async Task ReadAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), oldest = now - AnswerTime;
        // Nobody announces that the time to answer is over.
        await db.ChannelRequests.Where(r => r.Kind != ChannelRequestKind.Change && r.MadeAt <= oldest).ExecuteDeleteAsync(ct);
        ChannelProgress progress = await db.ChannelProgress.AsNoTracking().FirstAsync(ct);
        if (progress.RequestsNextAt > now)
        {
            return;
        }
        // Set before, so a reading that breaks off is not begun again at once. An announcement during it sets it again.
        DateTimeOffset retry = now + Again;
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, retry), ct);
        bool full = progress.RequestsReadAt is null || progress.RequestsFullAt is null || progress.RequestsFullAt <= now;
        int pages = 0;
        if (await db.ChannelAccounts.AnyAsync(a => a.Active && a.Platform == "Airbnb", ct))
        {
            HashSet<string> waiting = new(StringComparer.Ordinal);
            foreach ((string name, ChannelRequestKind kind) in Kinds)
            {
                DateTimeOffset upTo = !full ? progress.RequestsReadAt!.Value - Overlap : kind == ChannelRequestKind.Change ? now - Kept : oldest;
                await foreach (IReadOnlyList<JsonElement> page in channex.ListAsync($"live_feed?filter[event]={name}&order[inserted_at]=desc", CallKind.Bookings, ct))
                {
                    pages++;
                    waiting.UnionWith(await SaveAsync(page, kind, oldest, ct));
                    // The newest come first, so all that follow are older still.
                    if (PlatformBooking.Time(PlatformBooking.Object(page[^1], "attributes")) < upTo)
                    {
                        break;
                    }
                }
            }
            if (full)
            {
                await db.ChannelRequests.Where(r => !waiting.Contains(r.Id)).ExecuteDeleteAsync(ct);
            }
        }
        else
        {
            await db.ChannelRequests.ExecuteDeleteAsync(ct);
        }
        TimeSpan wait = PerPage * pages;
        DateTimeOffset all = now + (wait > Again ? wait : Again), next = full ? now.AddDays(1) : progress.RequestsFullAt!.Value;
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsReadAt, now)
            .SetProperty(p => p.RequestsFullAt, p => full ? all : p.RequestsFullAt), ct);
        await db.ChannelProgress.Where(p => p.RequestsNextAt == retry).ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, next), ct);
    }

    /// <summary>Saves those that wait and removes those that are answered. Returns the ids that wait.</summary>
    private async Task<List<string>> SaveAsync(IReadOnlyList<JsonElement> page, ChannelRequestKind kind, DateTimeOffset oldest, CancellationToken ct)
    {
        string[] properties = [.. page.Select(i => PlatformBooking.Text(PlatformBooking.Object(i, "attributes"), "property_id")).OfType<string>().Distinct()];
        string[] ids = [.. page.Select(i => PlatformBooking.Text(i, "id")).OfType<string>()];
        Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => properties.Contains(c.PropertyId!))
            .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        Dictionary<string, ChannelRequest> known = await db.ChannelRequests.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, ct);
        List<string> waiting = [];
        foreach (JsonElement item in page)
        {
            if (Read(item, kind, houses) is not { } r || (kind != ChannelRequestKind.Change && r.MadeAt <= oldest) || waiting.Contains(r.Id))
            {
                continue;
            }
            waiting.Add(r.Id);
            if (known.Remove(r.Id, out ChannelRequest? old))
            {
                db.Entry(old).CurrentValues.SetValues(r);
            }
            else
            {
                db.ChannelRequests.Add(r);
            }
        }
        db.ChannelRequests.RemoveRange(known.Values);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (CryptographicException e)
        {
            // One owner's key is gone. The requests of the others are saved.
            db.ChangeTracker.Clear();
            if (page.Count > 1)
            {
                foreach (JsonElement item in page)
                {
                    await SaveAsync([item], kind, oldest, ct);
                }
            }
            else
            {
                LogNotSaved(log, e, ids.FirstOrDefault());
            }
        }
        db.ChangeTracker.Clear();
        return waiting;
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

    [LoggerMessage(1, LogLevel.Critical, "Request {Request} could not be encrypted and is not saved.")]
    private static partial void LogNotSaved(ILogger log, Exception e, string? request);
}
