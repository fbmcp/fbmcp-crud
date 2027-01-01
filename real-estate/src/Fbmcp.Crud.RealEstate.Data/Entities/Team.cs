// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>What someone does for an owner at a house.</summary>
public enum HouseRole
{
    Coordinator,
    Cleaner,

    /// <summary>Only in an invitation: whoever accepts it owns the houses too, and is a <see cref="RealEstate.Data.CoOwner"/>.</summary>
    CoOwner,
}

/// <summary>Someone who accepted an invitation of an owner. What they may see is in <see cref="HouseMember"/>.</summary>
public sealed class TeamPerson : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";

    /// <summary>The Keycloak subject of the person.</summary>
    public string UserId { get; set; } = "";

    /// <summary>What the owner calls them.</summary>
    public Sealed? Name { get; set; }

    public Sealed Email { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>What one person may do with one house of someone else.</summary>
public sealed class HouseMember
{
    public Guid HouseId { get; set; }
    public string UserId { get; set; } = "";
    public HouseRole Role { get; set; }

    /// <summary>A coordinator may see how to reach guests and tenants.</summary>
    public bool SeesContacts { get; set; }

    /// <summary>They may see the codes of doors and lockers.</summary>
    public bool SeesCodes { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>
/// An invitation by email. The link in the email holds a secret, of which only the hash is kept. It works once, and
/// only for the account with that email.
/// </summary>
public sealed class Invitation : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public byte[] TokenHash { get; set; } = [];
    public Sealed Email { get; set; } = "";
    public Sealed? Name { get; set; }

    /// <summary>The Keycloak subject of the owner who sent it.</summary>
    public string InvitedBy { get; set; } = "";

    /// <summary>Only for a co-owner, who sees with whom they own.</summary>
    public Sealed? InviterEmail { get; set; }

    public HouseRole Role { get; set; }
    public bool SeesContacts { get; set; }
    public bool SeesCodes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>When it was accepted or taken back. It stays until it expires, so that invitations can be counted.</summary>
    public DateTimeOffset? ClosedAt { get; set; }

    public List<InvitationHouse> Houses { get; } = [];
}

public sealed class InvitationHouse
{
    public Guid InvitationId { get; set; }
    public Guid HouseId { get; set; }
}

/// <summary>The code of a door, a gate or a locker.</summary>
public sealed class HouseCode
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public Sealed Label { get; set; } = "";
    public Sealed Code { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Someone other than the owner looked at a code. The database writes it when it gives the code out.</summary>
public sealed class CodeView
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }

    /// <summary>Null: the owner has deleted the code since.</summary>
    public Guid? CodeId { get; set; }

    public string UserId { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public enum CleaningState { Planned, Done, Cancelled }

/// <summary>
/// The cleaning after one stay. It holds dates and nothing about the guest. It outlives the stay, so that whoever cleans
/// hears that it is cancelled.
/// </summary>
public sealed class Cleaning
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }

    /// <summary>The booking or tenancy.</summary>
    public Guid StayId { get; set; }

    public DateOnly ArrivesOn { get; set; }

    /// <summary>The day the guest leaves, which is the day to clean.</summary>
    public DateOnly LeavesOn { get; set; }

    /// <summary>When the next guest comes; null: nobody is booked.</summary>
    public DateOnly? NextArrival { get; set; }

    public CleaningState State { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public string? DoneBy { get; set; }

    /// <summary>The day to clean for which the evening reminder was made.</summary>
    public DateOnly? RemindedFor { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum NoticeKind
{
    New,
    Moved,
    Cancelled,

    /// <summary>A guest now arrives on the day of the cleaning.</summary>
    Urgent,
    Tomorrow,
}

/// <summary>What someone who cleans has to hear. It holds no more than the cleaning.</summary>
public sealed class Notice
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public Guid CleaningId { get; set; }
    public string UserId { get; set; } = "";
    public NoticeKind Kind { get; set; }
    public DateOnly LeavesOn { get; set; }

    /// <summary>The day it was before, when it moved.</summary>
    public DateOnly? Before { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SeenAt { get; set; }

    /// <summary>When the email about it is due; null: it was sent, or none is needed.</summary>
    public DateTimeOffset? MailAt { get; set; }
}

/// <summary>A house whose cleanings have to be compared with its stays. The database adds it itself when something changes.</summary>
public sealed class CleaningWish
{
    public Guid HouseId { get; set; }

    /// <summary>The house just got its first cleaner, for whom nothing has changed.</summary>
    public bool Quiet { get; set; }

    public DateTimeOffset AskedAt { get; set; }
}

/// <summary>A remark on a task, by the owner or a coordinator.</summary>
public sealed class TaskNote
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public Guid TaskId { get; set; }

    /// <summary>The Keycloak subject of whoever wrote it.</summary>
    public string AuthorId { get; set; } = "";

    public Sealed Text { get; set; } = "";
    public DateTimeOffset WrittenAt { get; set; }
}
