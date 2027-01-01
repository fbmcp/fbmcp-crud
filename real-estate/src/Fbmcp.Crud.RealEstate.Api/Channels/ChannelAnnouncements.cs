// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// What Channex announces. Only its kind and the property are read, and noted as something to look at: what happened is
/// always asked of Channex itself.
/// </summary>
internal sealed class ChannelAnnouncements(RealEstateDbContext db, TimeProvider time)
{
    public async Task NoteAsync(Stream announcement, CancellationToken ct)
    {
        JsonElement message = default;
        try
        {
            using JsonDocument d = await JsonDocument.ParseAsync(announcement, default, ct);
            message = d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement.Clone() : default;
        }
        catch (JsonException)
        {
            // Then all bookings are looked at.
        }
        await db.AnnouncedAsync(message, time.GetUtcNow(), ct);
    }
}
