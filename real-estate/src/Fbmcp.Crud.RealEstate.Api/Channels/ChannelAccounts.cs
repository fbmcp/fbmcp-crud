// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Reads which platform accounts sell each house. A new account already has bookings: they are asked for once, and the
/// first account's house opens its nights only after they had time to arrive. The house whose owner is linking an
/// account is looked at every minute; the list of all accounts is read less often the longer it is.
/// </summary>
internal sealed partial class ChannelAccounts(RealEstateDbContext db, ChannexClient channex, TimeProvider time, ILogger<ChannelAccounts> log)
{
    /// <summary>Channex loads the bookings in the background and does not say when it is done.</summary>
    internal static readonly TimeSpan ImportTime = TimeSpan.FromMinutes(3);

    /// <summary>How long after opening the page an owner may still be linking: its key lives 15 minutes.</summary>
    public static readonly TimeSpan LinkTime = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan Often = TimeSpan.FromMinutes(1);

    /// <summary>The time each page of the whole list adds until it is read again.</summary>
    private static readonly TimeSpan PerPage = TimeSpan.FromSeconds(6);

    private const string Import = "load_future_reservations";

    /// <summary>Reads what is due.</summary>
    public async Task ReadAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (await db.ChannelProgress.AnyAsync(p => p.AccountsNextAt == null || p.AccountsNextAt <= now, ct))
        {
            // Set before, so a reading that breaks off is not begun again at once.
            DateTimeOffset soon = now + Often;
            await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.AccountsNextAt, soon), ct);
            await ReadAllAsync(now, ct);
        }
        while (await db.Channels.AsNoTracking().Where(c => c.AccountsNextAt <= now).OrderBy(c => c.AccountsNextAt).FirstOrDefaultAsync(ct) is { } link)
        {
            DateTimeOffset? next = link.AccountsUntil > now ? now + Often : null;
            if (link.PropertyId is { } property)
            {
                try
                {
                    await ReadHouseAsync(property, link.HouseId, ct);
                }
                catch (ChannexException e)
                {
                    LogNotRead(log, e, link.HouseId);
                    db.ChangeTracker.Clear();
                    next = now + Often;
                }
            }
            // Asked for again during the call: then it stays due.
            await db.Channels.Where(c => c.HouseId == link.HouseId && c.AccountsNextAt == link.AccountsNextAt)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.AccountsNextAt, next), ct);
        }
        await OpenNightsAsync(ct);
    }

    private async Task ReadAllAsync(DateTimeOffset now, CancellationToken ct)
    {
        int pages = 0;
        if (await db.Channels.AnyAsync(c => c.PropertyId != null, ct))
        {
            await foreach (IReadOnlyList<JsonElement> page in channex.ListAsync("channels", CallKind.OtherLater, ct))
            {
                pages++;
                await SaveAsync(page, now, ct);
            }
            // An account can slip to another page while the list is read, so a missing one is looked for by its house.
            var missing = await db.ChannelAccounts.Where(a => a.SeenAt < now)
                .Select(a => new { a.HouseId, Property = db.Channels.Where(c => c.HouseId == a.HouseId).Select(c => c.PropertyId).FirstOrDefault() })
                .Distinct().ToListAsync(ct);
            foreach (var m in missing.Where(m => m.Property is not null))
            {
                await ReadHouseAsync(m.Property!, m.HouseId, ct);
            }
        }
        TimeSpan wait = PerPage * pages;
        DateTimeOffset next = now + (wait > Often ? wait : Often);
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.AccountsNextAt, next), ct);
    }

    private async Task ReadHouseAsync(string property, Guid house, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<string> there = [];
        await foreach (IReadOnlyList<JsonElement> page in channex.ListAsync($"channels?filter[property_id]={Uri.EscapeDataString(property)}", CallKind.OtherLater, ct))
        {
            there.AddRange(page.Where(i => List(PlatformBooking.Object(i, "attributes"), "properties").Contains(property))
                .Select(i => PlatformBooking.Text(i, "id")).OfType<string>());
            await SaveAsync(page, now, ct);
        }
        // Read to its end, so what is not in it is no longer linked.
        await db.ChannelAccounts.Where(a => a.HouseId == house && !there.Contains(a.ExternalId)).ExecuteDeleteAsync(ct);
    }

    private async Task SaveAsync(IReadOnlyList<JsonElement> page, DateTimeOffset now, CancellationToken ct)
    {
        string[] properties = [.. page.SelectMany(i => List(PlatformBooking.Object(i, "attributes"), "properties")).Distinct()];
        string[] accounts = [.. page.Select(i => PlatformBooking.Text(i, "id")).OfType<string>()];
        Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => properties.Contains(c.PropertyId!))
            .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        Dictionary<(Guid, string), ChannelAccount> known = await db.ChannelAccounts.Where(a => accounts.Contains(a.ExternalId))
            .ToDictionaryAsync(a => (a.HouseId, a.ExternalId), ct);
        var toImport = new HashSet<string>(StringComparer.Ordinal);
        var linked = new HashSet<Guid>();
        foreach (JsonElement item in page)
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
                if (!known.TryGetValue((house, id), out ChannelAccount? account))
                {
                    known[(house, id)] = account = new ChannelAccount { HouseId = house, ExternalId = id };
                    db.ChannelAccounts.Add(account);
                }
                account.SeenAt = now;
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
                        linked.Add(house);
                    }
                }
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        // Also a house whose reviews were read before: this account has others.
        await db.Channels.Where(c => linked.Contains(c.HouseId)).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, (DateTimeOffset?)null), ct);

        foreach (string id in toImport)
        {
            // Only the houses of ours that wait for it: the others have their bookings.
            IQueryable<ChannelAccount> rows = db.ChannelAccounts.Where(a => a.ExternalId == id && a.ImportedAt == null);
            try
            {
                await channex.ImportAsync(id, ct);
                DateTimeOffset asked = time.GetUtcNow();
                await db.Channels.Where(c => rows.Any(a => a.HouseId == c.HouseId))
                    .ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, (DateTimeOffset?)null), CancellationToken.None);
                await rows.ExecuteUpdateAsync(u => u.SetProperty(a => a.ImportedAt, asked).SetProperty(a => a.Error, (string?)null), CancellationToken.None);
            }
            catch (ChannexException e) when (e.NotSent)
            {
                // The next reading asks again.
            }
            catch (ChannexException e)
            {
                LogNotImported(log, e, id);
                string why = PlatformBooking.Cut($"Its bookings could not be read. {e.Message}", 500)!;
                await rows.ExecuteUpdateAsync(u => u.SetProperty(a => a.Error, why), CancellationToken.None);
            }
        }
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

    [LoggerMessage(2, LogLevel.Warning, "The platform accounts of house {House} could not be read. It is tried again.")]
    private static partial void LogNotRead(ILogger log, Exception e, Guid house);

    [LoggerMessage(1, LogLevel.Warning, "The bookings of the platform account {Account} could not be asked for. It is tried again.")]
    private static partial void LogNotImported(ILogger log, Exception e, string account);
}
