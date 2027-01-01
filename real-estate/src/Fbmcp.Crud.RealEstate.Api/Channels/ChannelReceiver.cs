// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text.Json;
using Fbmcp.Auth.Keys;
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
    /// <summary>When to look again for a booking whose receipt could not be told because no call was left.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(1);

    /// <summary>When to look again for a booking that could not be saved, or whose receipt Channex refused.</summary>
    private static readonly TimeSpan Later = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Reads all that is waiting, to the end, and returns how many pages that were. A house with a booking that could not
    /// be saved is marked: what is free there is not known, so no night may open for it. Nothing announces what stays
    /// waiting, so all is read again after a while.
    /// </summary>
    /// <param name="property">Only this one; null: all.</param>
    /// <param name="between">Runs after each page of a long list.</param>
    /// <exception cref="ChannexException">Not everything was read.</exception>
    public async Task<int> DrainAsync(string? property, Func<Task>? between, CancellationToken ct)
    {
        DateTimeOffset began = time.GetUtcNow();
        var unread = new Dictionary<Guid, string>();
        TimeSpan? again = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int left = 0, unknown = 0, pages = 0;
        while (true)
        {
            // Received versions leave the list, so the next ones move up to the page after those that stay.
            IReadOnlyList<JsonElement> page = await channex.FeedAsync(property, (left / ChannexClient.FeedPage) + 1, ct);
            pages++;
            (string Revision, string? Property)?[] all = [.. page.Select(PlatformBooking.Ids)];
            string[] properties = [.. all.Select(i => i?.Property).OfType<string>().Distinct()], revisions = [.. all.Select(i => i?.Revision).OfType<string>()];
            Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => properties.Contains(c.PropertyId!))
                .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
            // Saved before, but Channex was not told or did not take it.
            HashSet<string> saved = [.. await db.Bookings.Where(b => revisions.Contains(b.RevisionId!)).Select(b => b.RevisionId!).ToListAsync(ct)];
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
                    unknown++;
                    left++;
                    continue;
                }
                try
                {
                    if (!saved.Contains(ids.Revision) && await SaveAsync(house, PlatformBooking.Read(item), ct) is { } wait)
                    {
                        // Channex is not told, so the booking comes again and gets its guest then.
                        again = again < wait ? again : wait;
                        left++;
                        continue;
                    }
                }
                catch (Exception e) when (e is FormatException or DbUpdateException)
                {
                    db.ChangeTracker.Clear();
                    if (await ReplacedAsync(item, ct))
                    {
                        await TellAsync(ids.Revision, house);
                        continue;
                    }
                    LogUnread(log, e, ids.Revision, house);
                    again ??= Later;
                    unread[house] = e is FormatException ? $"A booking could not be read. {e.Message}" : "A booking could not be saved.";
                    left++;
                    continue;
                }
                finally
                {
                    db.ChangeTracker.Clear();
                }
                await TellAsync(ids.Revision, house);
            }
            foreach ((Guid house, string why) in unread)
            {
                // Marked at once: a long list must not leave time for a night to open.
                await db.Channels.Where(c => c.HouseId == house && c.ReceiveError != why).ExecuteUpdateAsync(u => u.SetProperty(c => c.ReceiveError, why), ct);
            }
            if (!anyNew || page.Count < ChannexClient.FeedPage)
            {
                break;
            }
            if (between is not null)
            {
                await between();
            }
        }
        if (unknown > 0)
        {
            LogUnknown(log, unknown);
        }
        List<Guid> held = [.. unread.Keys];
        await db.Channels.Where(c => c.ReceiveError != null && (property == null || c.PropertyId == property) && !held.Contains(c.HouseId))
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.ReceiveError, (string?)null), ct);
        if (again is { } later)
        {
            DateTimeOffset at = began + later;
            // What was announced during the reading stays due now.
            await db.ChannelProgress.Where(p => p.BookingsAskedAt == null || p.BookingsAskedAt <= began || p.BookingsAskedAt > at)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.BookingsAskedAt, at), ct);
        }
        return pages;

        async Task TellAsync(string revision, Guid house)
        {
            if (await AcknowledgeAsync(revision, house, ct) is { } wait)
            {
                left++;
                again = again < wait ? again : wait;
            }
        }
    }

    /// <summary>Whether a later version of the same booking is saved: then this one says nothing any more.</summary>
    private async Task<bool> ReplacedAsync(JsonElement item, CancellationToken ct) =>
        PlatformBooking.Version(item) is { } v
        && await db.Bookings.AnyAsync(b => b.ExternalId == v.Booking && b.RevisionAt > v.MadeAt, ct);

    /// <summary>The booking is saved, so a refusal of this one version must not stop the others.</summary>
    /// <returns>How long to wait before it is told again; null: Channex knows.</returns>
    private async Task<TimeSpan?> AcknowledgeAsync(string revision, Guid house, CancellationToken ct)
    {
        try
        {
            await channex.AcknowledgeAsync(revision, ct);
            return null;
        }
        catch (ChannexException e) when (e.NotSent)
        {
            // Reading comes before telling. It is told when calls are free again.
            return Soon;
        }
        catch (ChannexException e)
        {
            LogNotAcknowledged(log, e, revision, house);
            return Later;
        }
    }

    /// <summary>Saves the booking. Its nights are taken also when the details of its guest cannot be stored now.</summary>
    /// <returns>When it has to be read again for its guest; null: it is complete.</returns>
    private async Task<TimeSpan?> SaveAsync(Guid house, PlatformBooking p, CancellationToken ct)
    {
        try
        {
            await SaveAsync(house, p, guest: true, ct);
            return null;
        }
        catch (Exception e) when (e is KeysUnavailableException or CryptographicException)
        {
            db.ChangeTracker.Clear();
            LogNoGuest(log, e, p.RevisionId, house);
            await SaveAsync(house, p, guest: false, ct);
            return e is KeysUnavailableException ? Soon : Later;
        }
    }

    private async Task SaveAsync(Guid house, PlatformBooking p, bool guest, CancellationToken ct)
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
        b.RevisionAt = p.MadeAt;
        b.Source = p.Source;
        b.Channel = p.Channel;
        b.Guests = p.Guests;
        b.CheckIn = p.CheckIn;
        b.CheckOut = p.CheckOut;
        b.Status = p.Cancelled ? BookingStatus.Cancelled : BookingStatus.Confirmed;
        b.GrossAmount = p.Gross;
        b.Fees = p.Fees;
        b.Currency = p.Currency;
        b.UpdatedAt = now;
        await db.QueueNights(house, p.CheckIn, p.CheckOut, ct);
        if (!guest)
        {
            await db.SaveUnnamedAsync(b, now, ct);
        }
        else
        {
            // Only a version that is saved with everything counts as received.
            b.RevisionId = p.RevisionId;
            b.ReservationCode = p.ReservationCode;
            b.GuestName = p.GuestName ?? b.GuestName ?? "Guest";
            // A later version may come without them, or with stars in their place.
            b.GuestEmail = p.Email ?? b.GuestEmail;
            b.GuestPhone = p.Phone ?? b.GuestPhone;
            b.PlatformNotes = p.Notes;
            await db.SaveStayAsync(b, now, ct);
        }
        await db.Channels.Where(c => c.HouseId == house).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastReceivedAt, now), ct);
        await tx.CommitAsync(ct);
    }

    [LoggerMessage(1, LogLevel.Warning, "{Count} booking versions at Channex are for properties that no house here has. They are left waiting.")]
    private static partial void LogUnknown(ILogger log, int count);

    [LoggerMessage(2, LogLevel.Error, "Channex booking version {Revision} of house {House} could not be saved. No night of this house opens until it is.")]
    private static partial void LogUnread(ILogger log, Exception e, string revision, Guid house);

    [LoggerMessage(3, LogLevel.Warning, "Channex did not take the acknowledgement of booking version {Revision} of house {House}. The booking is saved.")]
    private static partial void LogNotAcknowledged(ILogger log, Exception e, string revision, Guid house);

    [LoggerMessage(4, LogLevel.Error, "Channex booking version {Revision} of house {House} is saved without its guest, whose details cannot be encrypted now. It is read again.")]
    private static partial void LogNoGuest(ILogger log, Exception e, string revision, Guid house);
}
