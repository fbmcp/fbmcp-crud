// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Reads the platforms' bookings into the calendars. A booking there has already happened, so it is always saved, also
/// when its nights are taken here. Channex is told a version was received only after it is saved.
/// </summary>
internal sealed partial class ChannelReceiver(RealEstateDbContext db, ChannexClient channex, TimeProvider time, ILogger<ChannelReceiver> log)
{
    /// <summary>
    /// Reads all that is waiting. Returns the houses with a booking that could not be saved: what is free there is not
    /// known, so no night may open for them.
    /// </summary>
    /// <exception cref="ChannexException">Not everything was read.</exception>
    public async Task<HashSet<Guid>> DrainAsync(CancellationToken ct)
    {
        Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => c.PropertyId != null)
            .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        var unread = new Dictionary<Guid, string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int left = 0;
        while (true)
        {
            // Received versions leave the list, so the next ones move up to the page after those that stay.
            IReadOnlyList<JsonElement> page = await channex.FeedAsync((left / ChannexClient.FeedPage) + 1, ct);
            bool anyNew = false;
            foreach (JsonElement item in page)
            {
                if (PlatformBooking.Ids(item) is not { } ids)
                {
                    throw new ChannexException("Channex's list of bookings could not be read.", down: true);
                }
                if (!seen.Add(ids.Revision))
                {
                    continue;
                }
                anyNew = true;
                if (ids.Property is null || !houses.TryGetValue(ids.Property, out Guid house))
                {
                    // Not ours to receive: another installation may use the same account.
                    LogUnknown(log, ids.Revision, ids.Property);
                    left++;
                    continue;
                }
                try
                {
                    await SaveAsync(house, PlatformBooking.Read(item), ct);
                }
                catch (Exception e) when (e is FormatException or DbUpdateException)
                {
                    db.ChangeTracker.Clear();
                    if (await ReplacedAsync(item, ct))
                    {
                        left += await AcknowledgeAsync(ids.Revision, house, ct) ? 0 : 1;
                        continue;
                    }
                    LogUnread(log, e, ids.Revision, house);
                    unread[house] = e is FormatException ? $"A booking could not be read. {e.Message}" : "A booking could not be saved.";
                    left++;
                    continue;
                }
                finally
                {
                    db.ChangeTracker.Clear();
                }
                left += await AcknowledgeAsync(ids.Revision, house, ct) ? 0 : 1;
            }
            if (!anyNew || page.Count < ChannexClient.FeedPage)
            {
                break;
            }
        }

        DateTimeOffset now = time.GetUtcNow();
        List<Guid> held = [.. unread.Keys];
        await db.Channels.Where(c => c.PropertyId != null).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastCheckedAt, now), ct);
        await db.Channels.Where(c => c.ReceiveError != null && !held.Contains(c.HouseId))
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.ReceiveError, (string?)null), ct);
        foreach ((Guid house, string why) in unread)
        {
            await db.Channels.Where(c => c.HouseId == house).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReceiveError, why), ct);
        }
        return [.. held];
    }

    /// <summary>Whether a later version of the same booking is saved: then this one says nothing any more.</summary>
    private async Task<bool> ReplacedAsync(JsonElement item, CancellationToken ct) =>
        PlatformBooking.Version(item) is { } v
        && await db.Bookings.AnyAsync(b => b.ExternalId == v.Booking && b.RevisionAt > v.MadeAt, ct);

    /// <summary>The booking is saved, so a refusal of this one version must not stop the others. It is told again next time.</summary>
    private async Task<bool> AcknowledgeAsync(string revision, Guid house, CancellationToken ct)
    {
        try
        {
            await channex.AcknowledgeAsync(revision, ct);
            return true;
        }
        catch (ChannexException e) when (!e.Down && e.Status != HttpStatusCode.TooManyRequests)
        {
            LogNotAcknowledged(log, e, revision, house);
            return false;
        }
    }

    private async Task SaveAsync(Guid house, PlatformBooking p, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(house, ct);
        Booking? b = await db.Bookings.FirstOrDefaultAsync(x => x.ExternalId == p.BookingId, ct);
        if (b is not null && (b.RevisionId == p.RevisionId || b.RevisionAt > p.MadeAt))
        {
            return;
        }
        DateTimeOffset now = time.GetUtcNow();
        // The owner may have typed this booking in before the platform was connected: it becomes this one, with their notes.
        b ??= await db.Bookings.Where(x => x.HouseId == house && x.ExternalId == null && x.Channel == p.Channel
                    && x.CheckIn == p.CheckIn && x.CheckOut == p.CheckOut && x.Status != BookingStatus.Cancelled)
            .OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (b is null)
        {
            b = new Booking { Id = Guid.CreateVersion7(), HouseId = house, CreatedAt = now };
            db.Bookings.Add(b);
        }
        else
        {
            await db.QueueNights(b.HouseId, b.CheckIn, b.CheckOut, ct);
        }
        b.HouseId = house;
        b.ExternalId = p.BookingId;
        b.RevisionId = p.RevisionId;
        b.RevisionAt = p.MadeAt;
        b.Source = p.Source;
        b.ReservationCode = p.ReservationCode;
        b.Channel = p.Channel;
        b.GuestName = p.GuestName ?? (b.GuestName.Length > 0 ? b.GuestName : "Guest");
        b.GuestEmail = p.Email;
        b.GuestPhone = p.Phone;
        b.Guests = p.Guests;
        b.CheckIn = p.CheckIn;
        b.CheckOut = p.CheckOut;
        b.Status = p.Cancelled ? BookingStatus.Cancelled : BookingStatus.Confirmed;
        b.GrossAmount = p.Gross;
        b.Fees = p.Fees;
        b.Currency = p.Currency;
        b.PlatformNotes = p.Notes;
        b.UpdatedAt = now;
        await db.QueueNights(house, p.CheckIn, p.CheckOut, ct);
        await db.SaveChangesAsync(ct);
        await db.Channels.Where(c => c.HouseId == house).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastReceivedAt, now), ct);
        await tx.CommitAsync(ct);
    }

    [LoggerMessage(1, LogLevel.Warning, "Channex booking version {Revision} is for property {Property}, which no house here has. It is left waiting.")]
    private static partial void LogUnknown(ILogger log, string revision, string? property);

    [LoggerMessage(2, LogLevel.Error, "Channex booking version {Revision} of house {House} could not be saved. No night of this house opens until it is.")]
    private static partial void LogUnread(ILogger log, Exception e, string revision, Guid house);

    [LoggerMessage(3, LogLevel.Warning, "Channex did not take the acknowledgement of booking version {Revision} of house {House}. The booking is saved.")]
    private static partial void LogNotAcknowledged(ILogger log, Exception e, string revision, Guid house);
}
