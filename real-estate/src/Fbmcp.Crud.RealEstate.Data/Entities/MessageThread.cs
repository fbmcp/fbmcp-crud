// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// A conversation with a guest at a booking platform. What was said is not kept here: fbmcp-messages keeps it. This says whose
/// it is, which stay it is about, and whether something in it changed that fbmcp-messages has not read yet.
/// </summary>
public sealed class MessageThread
{
    /// <summary>The channel manager's id.</summary>
    public string Id { get; set; } = "";

    /// <summary>No foreign key: the row outlives its house, to say that the house is gone.</summary>
    public Guid HouseId { get; set; }

    /// <summary>The channel manager's id of the booking, which may arrive here later than the first message; null: a question before booking.</summary>
    public string? BookingExternalId { get; set; }

    /// <summary>How the conversation looked in the last list, to notice what nobody announced.</summary>
    public string? Seen { get; set; }

    /// <summary>Counts the changes.</summary>
    public long Version { get; set; }

    /// <summary>The last change that fbmcp-messages has read.</summary>
    public long TakenVersion { get; set; }

    /// <summary>The house or the guest was deleted, so the conversation must be too. It never comes back.</summary>
    public bool Gone { get; set; }

    /// <summary>Failed readings, and when to try again.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset? RetryAt { get; set; }
}
