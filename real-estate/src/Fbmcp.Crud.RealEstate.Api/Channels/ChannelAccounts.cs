// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Reads which platform accounts sell each house. A new account already has bookings: they are asked for once, and the
/// first account's house opens its nights only after they had time to arrive.
/// </summary>
internal sealed partial class ChannelAccounts(RealEstateDbContext db, ChannexClient channex, TimeProvider time, ILogger<ChannelAccounts> log)
{
    /// <summary>Channex loads the bookings in the background and does not say when it is done.</summary>
    internal static readonly TimeSpan ImportTime = TimeSpan.FromMinutes(3);

    private const string Import = "load_future_reservations";
    private const int Pages = 50;

    /// <summary>Call it right after the bookings were read: it may let nights open.</summary>
    public async Task ReadAsync(CancellationToken ct)
    {
        Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => c.PropertyId != null)
            .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        if (houses.Count == 0)
        {
            return;
        }
        IReadOnlyList<JsonElement> all = await channex.ListAsync("channels", Pages, ct);
        Dictionary<(Guid, string), ChannelAccount> known = await db.ChannelAccounts.ToDictionaryAsync(a => (a.HouseId, a.ExternalId), ct);
        var toImport = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in all)
        {
            JsonElement a = PlatformBooking.Object(item, "attributes");
            if (PlatformBooking.Text(item, "id") is not { } id)
            {
                continue;
            }
            string code = PlatformBooking.Text(a, "channel") ?? "";
            string? amount = PlatformBooking.Text(PlatformBooking.Object(a, "settings"), "booking_amount_settings");
            foreach (Guid house in List(a, "properties").Where(houses.ContainsKey).Select(p => houses[p]).Distinct())
            {
                if (!known.Remove((house, id), out ChannelAccount? account))
                {
                    account = new ChannelAccount { HouseId = house, ExternalId = id };
                    db.ChannelAccounts.Add(account);
                }
                account.Platform = Name(code);
                account.Active = a.TryGetProperty("is_active", out JsonElement on) && on.ValueKind == JsonValueKind.True;
                account.WrongAmount = code == "AirBNB" && amount is not (null or "Payout Amount");
                if (account is { Active: true, WrongAmount: false, ImportedAt: null })
                {
                    if (List(a, "actions").Contains(Import))
                    {
                        toImport.Add(id);
                    }
                    else
                    {
                        account.ImportedAt = time.GetUtcNow();
                    }
                }
            }
        }
        // What is left is no longer linked.
        db.ChannelAccounts.RemoveRange(known.Values);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        foreach (string id in toImport)
        {
            // Only the houses of ours that wait for it: the others have their bookings.
            IQueryable<ChannelAccount> rows = db.ChannelAccounts.Where(a => a.ExternalId == id && a.ImportedAt == null);
            try
            {
                await channex.ImportAsync(id, ct);
                DateTimeOffset now = time.GetUtcNow();
                await rows.ExecuteUpdateAsync(u => u.SetProperty(a => a.ImportedAt, now).SetProperty(a => a.Error, (string?)null), CancellationToken.None);
            }
            catch (ChannexException e) when (!e.Down)
            {
                LogNotImported(log, e, id);
                string why = PlatformBooking.Cut($"Its bookings could not be read. {e.Message}", 500)!;
                await rows.ExecuteUpdateAsync(u => u.SetProperty(a => a.Error, why), CancellationToken.None);
            }
        }
        await OpenNightsAsync(ct);
    }

    private async Task OpenNightsAsync(CancellationToken ct)
    {
        DateTimeOffset arrived = time.GetUtcNow() - ImportTime;
        List<Guid> ready = await db.Channels.Where(c => c.NightsHeld
                && db.ChannelAccounts.Any(a => a.HouseId == c.HouseId && a.Active && a.ImportedAt <= arrived))
            .Select(c => c.HouseId).ToListAsync(ct);
        foreach (Guid house in ready)
        {
            await using IDbContextTransaction tx = await db.LockCalendar(house, ct);
            await db.Channels.Where(c => c.HouseId == house).ExecuteUpdateAsync(u => u.SetProperty(c => c.NightsHeld, false), ct);
            db.QueueAll(house, ChannelChangeKind.Nights);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private static string Name(string code) => code switch
    {
        "AirBNB" => "Airbnb",
        "BookingCom" => "Booking.com",
        "" => "Another platform",
        _ => PlatformBooking.Cut(code, 100)!,
    };

    private static IEnumerable<string> List(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)
            : [];

    [LoggerMessage(1, LogLevel.Warning, "The bookings of the platform account {Account} could not be asked for. It is tried again.")]
    private static partial void LogNotImported(ILogger log, Exception e, string account);
}
