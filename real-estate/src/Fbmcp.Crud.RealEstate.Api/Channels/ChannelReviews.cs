// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Reads the guests' reviews. The newest are read when Channex announces one. Once a day those of the last months are
/// read, which can still change, and any whose announcement was lost. All of a house are read when it is new, when one
/// of them changed, and once a month. A review that Channex no longer lists is kept: an account can be
/// unlinked, or a list can be incomplete, and what the guests wrote is still true.
/// </summary>
internal sealed partial class ChannelReviews(
    RealEstateDbContext db, ChannexClient channex, ChannexOptions options, TimeProvider time, ILogger<ChannelReviews> log)
{
    private const long Key = 0x4348_414E_4E45_5C;
    public const int MaxText = 20_000;

    /// <summary>Houses whose reviews are all read in one round, so the newest of the others do not wait for long.</summary>
    private const int Houses = 20;

    /// <summary>After a reading of the newest that broke off.</summary>
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Overlap = TimeSpan.FromHours(1);

    /// <summary>A review can be opened, changed or answered for about three months.</summary>
    private static readonly TimeSpan Changes = TimeSpan.FromDays(120);

    private static readonly TimeSpan HouseAgain = TimeSpan.FromDays(30);

    /// <summary>After an account is linked, Channex may take a while to fetch the reviews it already has, so all are read again.</summary>
    private static readonly TimeSpan[] AfterLinking = [TimeSpan.FromHours(1), TimeSpan.FromDays(1)];
    private static readonly TimeSpan HouseRetry = TimeSpan.FromHours(1);

    /// <summary>A reply that is not under the review after this long did not arrive.</summary>
    internal static readonly TimeSpan Arrival = TimeSpan.FromHours(1);

    public async Task RunAsync(CancellationToken ct)
    {
        if (!options.Reviews || !await db.Channels.AnyAsync(ct))
        {
            return;
        }
        try
        {
            await ChannelLock.RunAsync(db, Key, async () =>
            {
                await NewestAsync(ct);
                await HousesAsync(ct);
            }, ct);
        }
        catch (ChannexException e)
        {
            // Bookings are read and nights are sent without it.
            LogNotRead(log, e);
            db.ChangeTracker.Clear();
        }
    }

    private async Task NewestAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), retry = now + Again, tomorrow = now.AddDays(1);
        ChannelProgress progress = await db.ChannelProgress.AsNoTracking().FirstAsync(ct);
        if (progress.ReviewsNextAt > now || !await db.Channels.AnyAsync(c => c.ReviewsOn, ct))
        {
            return;
        }
        // Set before, so a reading that breaks off is not begun again at once. An announcement during it sets it again.
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsNextAt, retry), ct);
        bool full = progress.ReviewsReadAt is null || progress.ReviewsFullAt is null || progress.ReviewsFullAt <= now;
        DateTimeOffset upTo = full ? now - Changes : progress.ReviewsReadAt!.Value - Overlap;
        await foreach (IReadOnlyList<JsonElement> page in channex.ListAsync("reviews?order[received_at]=desc", CallKind.Reviews, ct))
        {
            await SaveAsync(page, ct);
            // The newest come first, so all that follow are older still.
            if (At(PlatformBooking.Object(page[^1], "attributes"), "received_at") < upTo)
            {
                break;
            }
        }
        await db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsReadAt, now)
            .SetProperty(p => p.ReviewsFullAt, p => full ? tomorrow : p.ReviewsFullAt), ct);
        DateTimeOffset next = full ? tomorrow : progress.ReviewsFullAt!.Value;
        await db.ChannelProgress.Where(p => p.ReviewsNextAt == retry).ExecuteUpdateAsync(u => u.SetProperty(p => p.ReviewsNextAt, next), ct);
    }

    private async Task HousesAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<ChannelLink> due = await db.Channels.AsNoTracking()
            .Where(c => c.PropertyId != null && (c.ReviewsNextAt == null || c.ReviewsNextAt <= now)
                        && db.ChannelAccounts.Any(a => a.HouseId == c.HouseId && a.Active && a.ImportedAt != null))
            .OrderBy(c => c.ReviewsNextAt != null).ThenBy(c => c.ReviewsNextAt).ThenBy(c => c.HouseId).Take(Houses).ToListAsync(ct);
        foreach (ChannelLink link in due)
        {
            IQueryable<ChannelLink> row = db.Channels.Where(c => c.HouseId == link.HouseId);
            DateTimeOffset? linked = await db.ChannelAccounts.Where(a => a.HouseId == link.HouseId && a.Active).MaxAsync(a => a.ImportedAt, ct);
            DateTimeOffset retry = now + HouseRetry;
            DateTimeOffset again = AfterLinking.Select(t => linked + t).FirstOrDefault(t => t > now) ?? now + HouseAgain;
            // Set before: a change that is announced while it is read sets it to now again.
            await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, retry), ct);
            try
            {
                if (!link.ReviewsOn)
                {
                    await channex.SwitchGuestsOnAsync(link.PropertyId!, ct);
                    await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsOn, true), ct);
                }
                await foreach (IReadOnlyList<JsonElement> page in channex.ListAsync(
                    $"reviews?filter[property_id]={Uri.EscapeDataString(link.PropertyId!)}&order[received_at]=desc", CallKind.Reviews, ct))
                {
                    await SaveAsync(page, ct);
                }
                // Also a reply to a review that is not listed any more, or it would be on its way for ever.
                await GiveBackAsync(db.Reviews.Where(r => r.HouseId == link.HouseId), now, ct);
                await row.Where(c => c.ReviewsNextAt == retry).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsNextAt, again), ct);
            }
            catch (ChannexException e) when (!e.Down && !e.NotSent)
            {
                // Only this house's. The next one is read.
                LogHouseNotRead(log, e, link.HouseId);
                db.ChangeTracker.Clear();
            }
        }
    }

    internal async Task SaveAsync(IReadOnlyList<JsonElement> page, CancellationToken ct)
    {
        try
        {
            await SavePageAsync(page, ct);
        }
        catch (CryptographicException e)
        {
            // One owner's key is gone. The reviews of the others are saved.
            db.ChangeTracker.Clear();
            if (page.Count == 1)
            {
                LogNotSaved(log, e, PlatformBooking.Text(page[0], "id"));
                return;
            }
            foreach (JsonElement item in page)
            {
                await SaveAsync([item], ct);
            }
        }
    }

    private async Task SavePageAsync(IReadOnlyList<JsonElement> page, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        var items = page.Select(i => (Item: i, Id: PlatformBooking.Text(i, "id"), Property: PlatformBooking.Related(i, "property"), Booking: PlatformBooking.Related(i, "booking")))
            .Where(x => x.Id is { Length: <= 64 } && x.Property is not null).DistinctBy(x => x.Id).ToList();
        string[] ids = [.. items.Select(x => x.Id!)], properties = [.. items.Select(x => x.Property!).Distinct()];
        string[] stays = [.. items.Select(x => x.Booking).OfType<string>().Distinct()];
        Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => properties.Contains(c.PropertyId!))
            .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        var bookings = await db.Bookings.AsNoTracking().Where(b => stays.Contains(b.ExternalId!))
            .Select(b => new { b.ExternalId, b.Id, b.HouseId, Forgotten = b.ForgottenAt != null }).ToDictionaryAsync(b => b.ExternalId!, StringComparer.Ordinal, ct);
        Dictionary<string, Review> known = await db.Reviews.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, ct);
        List<string> changed = [];
        foreach ((JsonElement item, string? id, string? property, string? booking) in items)
        {
            JsonElement a = PlatformBooking.Object(item, "attributes");
            if (!houses.TryGetValue(property!, out Guid house) || (At(a, "received_at") ?? At(a, "inserted_at")) is not { } at)
            {
                continue;
            }
            if (!known.TryGetValue(id!, out Review? r))
            {
                db.Reviews.Add(r = new Review { Id = id! });
            }
            // Of a guest who was deleted only the score is taken.
            bool isHidden = Yes(a, "is_hidden"), forgotten = r.Forgotten || (booking is not null && bookings.TryGetValue(booking, out var of) && of.Forgotten);
            bool hidden = isHidden || forgotten;
            string? text = hidden ? null : PlatformBooking.Cut(PlatformBooking.Text(a, "content"), MaxText);
            if (r.Text?.Text != text)
            {
                r.Text = text;
                r.TextVersion++;
                r.English = null;
                r.Attempts = 0;
                r.RetryAt = null;
                r.UrgentSeenAt = null;
                if (!r.SortedByOwner)
                {
                    r.SortedAt = null;
                    r.Urgent = false;
                }
                changed.Add(r.Id);
            }
            r.HouseId = house;
            r.BookingId = booking is not null && bookings.TryGetValue(booking, out var stay) && stay.HouseId == house ? stay.Id : null;
            r.Platform = Platform(PlatformBooking.Text(a, "ota"));
            r.GuestName = hidden ? null : PlatformBooking.Cut(PlatformBooking.Text(a, "guest_name"), 200);
            r.Hidden = isHidden;
            r.Forgotten = forgotten;
            r.Score = isHidden ? null : Points(a, "overall_score");
            string scores = isHidden ? "{}" : Scores(a);
            // PostgreSQL gives the same JSON back with other spaces.
            r.Scores = JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(r.Scores), JsonSerializer.Deserialize<JsonElement>(scores)) ? r.Scores : scores;
            List<string> tags = isHidden ? [] : Tags(a);
            r.Tags = r.Tags.SequenceEqual(tags) ? r.Tags : tags;
            r.Replied = Yes(a, "is_replied");
            r.WrittenAt = at;
            r.AnswerBy = At(a, "expired_at");
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        // The owner may be working on a reply right now, so each step changes only what is still as it says.
        await db.ReviewMentions.Where(m => changed.Contains(m.ReviewId) && !m.Review!.SortedByOwner).ExecuteDeleteAsync(ct);
        IQueryable<Review> these = db.Reviews.Where(r => ids.Contains(r.Id));
        await these.Where(r => r.Replied && r.ReplyState != ReplyState.Posted)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyState, ReplyState.Posted).SetProperty(r => r.Reply, (string?)null)
                .SetProperty(r => r.ReplyEnglish, (string?)null).SetProperty(r => r.ReplyError, (string?)null)
                .SetProperty(r => r.ReplyEdited, false).SetProperty(r => r.ReplyOutdated, false), ct);
        await these.Where(r => !r.Replied && r.ReplyState == ReplyState.Posted).ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyState, ReplyState.None), ct);
        await db.Reviews.Where(r => changed.Contains(r.Id) && r.ReplyState == ReplyState.Ready && !r.ReplyEdited)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyState, ReplyState.None).SetProperty(r => r.Reply, (string?)null)
                .SetProperty(r => r.ReplyEnglish, (string?)null), ct);
        await db.Reviews.Where(r => changed.Contains(r.Id) && r.ReplyState == ReplyState.Ready)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyOutdated, true), ct);
        await GiveBackAsync(these, now, ct);
    }

    /// <summary>The replies that should be at the platform by now and are not go back to the owner.</summary>
    private static Task<int> GiveBackAsync(IQueryable<Review> read, DateTimeOffset now, CancellationToken ct)
    {
        DateTimeOffset gone = now - Arrival;
        return read.Where(r => r.ReplyState == ReplyState.Sending && r.ReplyAt < gone)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReplyState, ReplyState.Ready).SetProperty(r => r.ReplyError, r => "It is not certain that your reply was posted. Look at " + r.Platform + " first: posting it again could show it twice."), ct);
    }

    internal static string Platform(string? ota) => ota?.ToUpperInvariant() switch
    {
        "AIRBNB" => "Airbnb",
        "BOOKINGCOM" or "BOOKING.COM" => "Booking.com",
        _ => PlatformBooking.Cut(ota, 100) ?? "Other",
    };

    private static string Scores(JsonElement a)
    {
        var scores = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        if (a.TryGetProperty("scores", out JsonElement all) && all.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement one in all.EnumerateArray().Take(20))
            {
                if (PlatformBooking.Text(one, "category") is { Length: <= 40 } name && Points(one, "score") is { } points)
                {
                    // Channex writes it both ways.
                    scores[name == "clean" ? "cleanliness" : name] = points;
                }
            }
        }
        return JsonSerializer.Serialize(scores);
    }

    private static List<string> Tags(JsonElement a) =>
        a.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Array
            ? [.. tags.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).Where(t => t.Length is > 0 and <= 100).Take(50)]
            : [];

    private static decimal? Points(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v)
        && decimal.TryParse(v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d)
        && d is >= 0m and <= 10m ? Math.Round(d, 2) : null;

    private static bool Yes(JsonElement a, string name) => a.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? At(JsonElement a, string name) =>
        DateTimeOffset.TryParse(PlatformBooking.Text(a, name), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at) ? at : null;

    [LoggerMessage(1, LogLevel.Warning, "The guests' reviews could not be read. It is tried again.")]
    private static partial void LogNotRead(ILogger log, Exception e);

    [LoggerMessage(2, LogLevel.Warning, "The reviews of house {House} could not be read. It is tried again in an hour.")]
    private static partial void LogHouseNotRead(ILogger log, Exception e, Guid house);

    [LoggerMessage(3, LogLevel.Critical, "Review {Review} could not be encrypted and is not saved.")]
    private static partial void LogNotSaved(ILogger log, Exception e, string? review);
}
