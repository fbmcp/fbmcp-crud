// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Looks for conversations that changed without an announcement: what the owner wrote in a platform's own app, and what was
/// said before the house was linked. Each house has its own time of the day. It is read to the end, because Channex promises no
/// list with the latest change first. Only the news is noted here; fbmcp-messages reads what was said.
/// </summary>
internal sealed partial class ChannelMessages(
    RealEstateDbContext db, ChannexClient channex, ChannexOptions options, TimeProvider time, ILogger<ChannelMessages> log)
{
    private const long Key = 0x4348_414E_4E45_5D;

    private static readonly TimeSpan Daily = TimeSpan.FromDays(1);
    private static readonly TimeSpan Retry = TimeSpan.FromHours(1);

    /// <summary>After an account is linked, Channex may take a while to fetch the conversations it already has.</summary>
    private static readonly TimeSpan AfterLinking = TimeSpan.FromHours(1);

    /// <returns>Whether another house may be waiting.</returns>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        bool more = false;
        if (options.Messages)
        {
            await ChannelLock.RunAsync(db, Key, async () => more = await NextHouseAsync(ct), ct);
        }
        return more;
    }

    private async Task<bool> NextHouseAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        ChannelLink? link = await db.Channels.AsNoTracking()
            .Where(c => c.PropertyId != null && (c.MessagesNextAt == null || c.MessagesNextAt <= now)
                        && db.ChannelAccounts.Any(a => a.HouseId == c.HouseId && a.Active && a.ImportedAt != null))
            .OrderBy(c => c.MessagesNextAt != null).ThenBy(c => c.MessagesNextAt).ThenBy(c => c.HouseId).FirstOrDefaultAsync(ct);
        if (link is null)
        {
            return false;
        }
        IQueryable<ChannelLink> row = db.Channels.Where(c => c.HouseId == link.HouseId);
        DateTimeOffset? linked = await db.ChannelAccounts.Where(a => a.HouseId == link.HouseId && a.Active).MaxAsync(a => a.ImportedAt, ct);
        DateTimeOffset retry = now + Retry, next = linked + AfterLinking is { } soonAfter && soonAfter > now ? soonAfter : now + Daily;
        // Set before: someone who asks to look while it is read sets it to now again.
        await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.MessagesNextAt, retry), ct);
        try
        {
            if (!link.ReviewsOn)
            {
                await channex.SwitchGuestsOnAsync(link.PropertyId!, ct);
                await row.ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewsOn, true), ct);
            }
            await foreach (IReadOnlyList<JsonElement> page in channex.ListAsync(
                $"message_threads?filter[property_id]={Uri.EscapeDataString(link.PropertyId!)}&order[inserted_at]=desc", CallKind.MessagesLater, ct))
            {
                await NoteAsync(page, ct);
            }
            await row.Where(c => c.MessagesNextAt == retry).ExecuteUpdateAsync(u => u.SetProperty(c => c.MessagesNextAt, next), ct);
            return true;
        }
        catch (ChannexException e)
        {
            LogNotRead(log, e, link.HouseId);
            if (!e.Down && !e.NotSent)
            {
                // Only this house's. The next one is read.
                return true;
            }
            DateTimeOffset soon = now.AddMinutes(1);
            await row.Where(c => c.MessagesNextAt == retry).ExecuteUpdateAsync(u => u.SetProperty(c => c.MessagesNextAt, soon), ct);
            return false;
        }
    }

    private async Task NoteAsync(IReadOnlyList<JsonElement> page, CancellationToken ct)
    {
        var items = page.Select(i => (Id: PlatformBooking.Text(i, "id"), Property: PlatformBooking.Related(i, "property"),
                Booking: PlatformBooking.Cut(PlatformBooking.Related(i, "booking"), 100), Looks: Looks(i)))
            .Where(x => x.Id is { Length: <= 64 } && x.Property is not null).DistinctBy(x => x.Id).ToList();
        string[] ids = [.. items.Select(x => x.Id!)], properties = [.. items.Select(x => x.Property!).Distinct()];
        // Each goes to the house it names, whatever was asked for.
        Dictionary<string, Guid> houses = await db.Channels.AsNoTracking().Where(c => properties.Contains(c.PropertyId!))
            .ToDictionaryAsync(c => c.PropertyId!, c => c.HouseId, StringComparer.Ordinal, ct);
        Dictionary<string, string?> known = await db.MessageThreads.AsNoTracking().Where(t => ids.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Seen, StringComparer.Ordinal, ct);
        foreach ((string? id, string? property, string? booking, string looks) in items)
        {
            if (houses.TryGetValue(property!, out Guid house) && known.GetValueOrDefault(id!) != looks)
            {
                await db.ThreadChangedAsync(id!, house, booking, looks, ct);
            }
        }
    }

    /// <summary>What changes in a conversation's entry whenever something is said in it, or its booking or state changes.</summary>
    private static string Looks(JsonElement item)
    {
        JsonElement a = PlatformBooking.Object(item, "attributes");
        string count = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("message_count", out JsonElement n) ? n.ToString() : "";
        bool closed = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("is_closed", out JsonElement c) && c.ValueKind == JsonValueKind.True;
        return PlatformBooking.Cut($"{count}|{PlatformBooking.Text(PlatformBooking.Object(a, "last_message"), "inserted_at")}|{closed}|{PlatformBooking.Related(item, "booking")}", 300)!;
    }

    [LoggerMessage(1, LogLevel.Warning, "The conversations of house {House} could not be looked through. It is tried again.")]
    private static partial void LogNotRead(ILogger log, Exception e, Guid house);
}
