// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>Open: the platforms may sell the house. Closed: every night is closed there; bookings already made still arrive.</summary>
public enum ChannelLinkState { Open, Closed }

public enum ChannelChangeKind { Nights, Prices }

/// <summary>What a guest waits for: a stay (Booking), another date or price for one they have (Change), or an answer to a question (Inquiry).</summary>
public enum ChannelRequestKind { Booking, Change, Inquiry }

/// <summary>
/// A house's place at the channel manager (Channex), which passes its free nights and prices to the booking platforms.
/// The ids are kept when the owner closes it, so opening it again uses the same place.
/// </summary>
public sealed class ChannelLink
{
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public ChannelLinkState State { get; set; }

    /// <summary>Channex's ids, each saved as soon as it is made.</summary>
    public string? PropertyId { get; set; }

    public string? RoomTypeId { get; set; }
    public string? RatePlanId { get; set; }

    /// <summary>The house's name, address or contact changed since they were last sent.</summary>
    public bool DetailsChanged { get; set; }

    /// <summary>When its nights were first sent after it was opened; null: nothing is for sale yet.</summary>
    public DateTimeOffset? LiveAt { get; set; }

    /// <summary>
    /// Every night stays closed: the owner is linking the first account, and the bookings it already has are not read yet.
    /// </summary>
    public bool NightsHeld { get; set; }

    /// <summary>The house is in its owner's group at the channel manager.</summary>
    public bool Grouped { get; set; }

    /// <summary>When everything is put in the queue again, changed or not. Each house has its own time of the day.</summary>
    public DateTimeOffset? NextFullAt { get; set; }

    /// <summary>One worker sends for this house until then; null: none does.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>Channex said that this house has a new booking version, which was not looked for yet.</summary>
    public DateTimeOffset? BookingsAskedAt { get; set; }

    /// <summary>When to look at this house's platform accounts; null: only when all accounts are read.</summary>
    public DateTimeOffset? AccountsNextAt { get; set; }

    /// <summary>The owner may be linking an account: its accounts are looked at every minute until then.</summary>
    public DateTimeOffset? AccountsUntil { get; set; }

    /// <summary>The calls of the last minute, and until when Channex wants no more for this house.</summary>
    public List<DateTimeOffset> NightCalls { get; set; } = [];

    public List<DateTimeOffset> PriceCalls { get; set; } = [];
    public DateTimeOffset? NightsBlockedUntil { get; set; }
    public DateTimeOffset? PricesBlockedUntil { get; set; }

    public DateTimeOffset? LastSentAt { get; set; }
    public DateTimeOffset? LastReceivedAt { get; set; }

    /// <summary>Channex's app for guests is switched on for the house: it brings their reviews and their messages.</summary>
    public bool ReviewsOn { get; set; }

    /// <summary>When all reviews of the house are read again; null: they never were.</summary>
    public DateTimeOffset? ReviewsNextAt { get; set; }

    /// <summary>When the house's conversations with guests are looked through again; null: they never were.</summary>
    public DateTimeOffset? MessagesNextAt { get; set; }

    public string? SendError { get; set; }

    /// <summary>A booking of this house could not be read. What is free is not known, so no night may open.</summary>
    public string? ReceiveError { get; set; }

    /// <summary>Failed tries to make or update the house's place there, and when to try again.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset? RetryAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Nights of a connected house that changed and must be sent. It says which, not to what: what is sent is read when
/// it is sent, so an old value can never overwrite a newer one.
/// </summary>
public sealed class ChannelChange
{
    public long Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public ChannelChangeKind Kind { get; set; }

    /// <summary>The first night.</summary>
    public DateOnly From { get; set; }

    /// <summary>The day after the last night.</summary>
    public DateOnly To { get; set; }

    /// <summary>Nothing changed; it is sent once a day to be sure. It goes after everything else.</summary>
    public bool Routine { get; set; }

    /// <summary>A night of it may open, so it waits until the bookings were read again. Its taken nights are closed there already.</summary>
    public bool NeedsReading { get; set; }

    public int Attempts { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
}

/// <summary>How far this installation is with reading from Channex. One row.</summary>
public sealed class ChannelProgress
{
    public const int Only = 1;

    public int Id { get; set; } = Only;

    /// <summary>When all waiting bookings were last read to the end.</summary>
    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>The last change that was in the queue before that reading began: nights freed up to there may open.</summary>
    public long ReadUpTo { get; set; }

    /// <summary>How many pages that reading had.</summary>
    public int ReadPages { get; set; }

    /// <summary>Failed readings, and when to try again.</summary>
    public int ReadFailures { get; set; }

    public DateTimeOffset? ReadRetryAt { get; set; }

    /// <summary>When to read all bookings again: now, because someone asked, or later, because some could not be received.</summary>
    public DateTimeOffset? BookingsAskedAt { get; set; }

    /// <summary>When nights last opened. A guest may have booked one just before, so the bookings are read again after it.</summary>
    public DateTimeOffset? OpenedAt { get; set; }

    /// <summary>When all platform accounts are read again.</summary>
    public DateTimeOffset? AccountsNextAt { get; set; }

    /// <summary>When the newest guests' requests are read again, and when all of them are.</summary>
    public DateTimeOffset? RequestsNextAt { get; set; }

    public DateTimeOffset? RequestsFullAt { get; set; }

    /// <summary>When the requests were last read: older ones are known.</summary>
    public DateTimeOffset? RequestsReadAt { get; set; }

    /// <summary>When the newest reviews are read again, when those of the last months are, and when they were last read.</summary>
    public DateTimeOffset? ReviewsNextAt { get; set; }

    public DateTimeOffset? ReviewsFullAt { get; set; }
    public DateTimeOffset? ReviewsReadAt { get; set; }
}

/// <summary>
/// The calls Channex allows for the whole installation, counted here so that every running copy keeps to them and a
/// restart forgets nothing.
/// </summary>
public sealed class ChannelBudget
{
    public string Name { get; set; } = "";

    /// <summary>How many calls were free at <see cref="CountedAt"/>. More become free with time.</summary>
    public double Free { get; set; }

    public DateTimeOffset CountedAt { get; set; }

    /// <summary>Failures in a row, and until when no call goes out.</summary>
    public int Failures { get; set; }

    public DateTimeOffset? PausedUntil { get; set; }
}

/// <summary>
/// An owner's group at the channel manager. The page where accounts are linked shows a group's houses, so each owner
/// has their own: no owner can see another's houses there.
/// </summary>
public sealed class ChannelOwner : IOwned
{
    public string OwnerId { get; set; } = "";
    public string GroupId { get; set; } = "";
}

/// <summary>In the order in which they are removed: a group cannot go before its properties.</summary>
public enum LeftoverKind { Account, Property, Group }

/// <summary>
/// Something at the channel manager that belongs to nobody here any more and still has to be removed there. The database adds
/// it when a house or an owner goes, and the row goes once the channel manager has removed it.
/// </summary>
public sealed class ChannelLeftover : IOwned
{
    public LeftoverKind Kind { get; set; }

    /// <summary>The channel manager's id.</summary>
    public string ExternalId { get; set; } = "";

    /// <summary>Who had it. What belongs to one owner is removed in order.</summary>
    public string OwnerId { get; set; } = "";

    public int Attempts { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
}

/// <summary>A platform account that sells a house, as the channel manager last told it. One account can sell several houses.</summary>
public sealed class ChannelAccount
{
    public Guid HouseId { get; set; }
    public House? House { get; set; }

    /// <summary>The channel manager's id of the account.</summary>
    public string ExternalId { get; set; } = "";

    /// <summary>The platform's name, such as Airbnb.</summary>
    public string Platform { get; set; } = "";

    /// <summary>The owner switched it on.</summary>
    public bool Active { get; set; }

    /// <summary>It gives what the guest paid instead of the payout, so the income would be wrong.</summary>
    public bool WrongAmount { get; set; }

    /// <summary>When the bookings it already had were asked for; null: not yet.</summary>
    public DateTimeOffset? ImportedAt { get; set; }

    /// <summary>When it was last in Channex's list.</summary>
    public DateTimeOffset SeenAt { get; set; }

    public string? Error { get; set; }
}

/// <summary>A guest at a platform who waits for the owner's answer. The row goes away once it is answered or too late.</summary>
public sealed class ChannelRequest
{
    /// <summary>The channel manager's id of the request.</summary>
    public string Id { get; set; } = "";

    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public ChannelRequestKind Kind { get; set; }
    public Sealed GuestName { get; set; } = "";

    /// <summary>The nights asked for; null: they could not be read.</summary>
    public DateOnly? CheckIn { get; set; }

    public DateOnly? CheckOut { get; set; }
    public int? Guests { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }

    /// <summary>For a change: the channel manager's id of the booking.</summary>
    public string? BookingId { get; set; }

    public DateTimeOffset MadeAt { get; set; }
}
