// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Data;

public enum PropertyType { Detached, SemiDetached, Terraced, Flat, Other, Villa, Townhouse }

/// <summary>The unit the owner gives the size in. The size itself is always stored in square feet.</summary>
public enum SizeUnit { SquareFeet, SquareMetres }

public enum Tenure { Freehold, Leasehold }

/// <summary>How a house earns: nightly bookings, a monthly tenant, or not at all.</summary>
public enum RentalMode { ShortLet, LongLet, OwnUse }

public enum BookingChannel { Direct, Airbnb, Booking, Vrbo, Other }

/// <summary>Only confirmed bookings count as revenue; tentative ones still block the dates.</summary>
public enum BookingStatus { Tentative, Confirmed, Cancelled }

public enum MaintenanceCategory { Repair, Inspection, Cleaning, Garden, Safety, Renovation, Other }

public enum MaintenancePriority { Low, Normal, High, Urgent }

public enum MaintenanceStatus { Planned, InProgress, Done, Cancelled }

/// <summary>A recurring task gets its next one when it is marked done.</summary>
public enum Recurrence { None, Monthly, Quarterly, Yearly }

/// <summary>Open: the platforms may sell the house. Closed: every night is closed there; bookings already made still arrive.</summary>
public enum ChannelLinkState { Open, Closed }

public enum ChannelChangeKind { Nights, Prices }

/// <summary>What a guest waits for: a stay (Booking), another date or price for one they have (Change), or an answer to a question (Inquiry).</summary>
public enum ChannelRequestKind { Booking, Change, Inquiry }

public enum LedgerKind { Income, Expense }

/// <summary>
/// What a ledger entry is for. There is no "booking" category: confirmed bookings count as income by themselves,
/// so a booking's payout must not be entered again.
/// </summary>
public enum LedgerCategory { Rent, Mortgage, Tax, Insurance, Utilities, Maintenance, Management, Furnishing, Other }

/// <summary>A house one user owns. Every other row hangs off a house, so the owner check is always this row's.</summary>
public sealed class House
{
    public Guid Id { get; set; }

    /// <summary>The owner's Keycloak subject.</summary>
    public string OwnerId { get; set; } = "";

    public string Name { get; set; } = "";
    public string Address { get; set; } = "";

    /// <summary>Empty where addresses have none, such as in Dubai.</summary>
    public string Postcode { get; set; } = "";

    /// <summary>The id of a place in fbmcp-c's place list, such as <c>dubai/marsa-dubai</c>: the key into the market data.</summary>
    public string? PlaceId { get; set; }

    /// <summary>The ISO code all of the house's money is in.</summary>
    public string Currency { get; set; } = "";

    /// <summary>The part of the city the house is in, such as Kemptown or Shoreditch.</summary>
    public string? Neighbourhood { get; set; }

    public string? City { get; set; }
    public string? Country { get; set; }
    public PropertyType Type { get; set; }
    public Tenure Tenure { get; set; }
    public int? Bedrooms { get; set; }
    public int? Bathrooms { get; set; }

    /// <summary>The internal floor area in square feet.</summary>
    public int? SquareFeet { get; set; }

    public SizeUnit SizeUnit { get; set; }

    public int? YearBuilt { get; set; }
    public decimal? PurchasePrice { get; set; }
    public DateOnly? PurchaseDate { get; set; }

    /// <summary>What the owner thinks it is worth now, or asks for it.</summary>
    public decimal? CurrentValue { get; set; }

    public RentalMode RentalMode { get; set; }

    /// <summary>The usual price of a night, for short lets. <see cref="NightPrice"/> says where a night differs.</summary>
    public decimal? NightlyRate { get; set; }

    /// <summary>The usual shortest stay, in nights.</summary>
    public int? MinNights { get; set; }

    public int? MaxGuests { get; set; }

    /// <summary>An IANA time zone, such as <c>Asia/Dubai</c>.</summary>
    public string? TimeZone { get; set; }

    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>The rent a month, for long lets.</summary>
    public decimal? MonthlyRent { get; set; }

    public string? Notes { get; set; }
    public bool Archived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<Booking> Bookings { get; } = [];
    public List<Tenancy> Tenancies { get; } = [];
    public List<NightPrice> Prices { get; } = [];
    public List<MaintenanceTask> Maintenance { get; } = [];
    public List<LedgerEntry> Ledger { get; } = [];
}

/// <summary>A stay: check-in day to check-out day (the check-out night is not booked).</summary>
public sealed class Booking
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public string GuestName { get; set; } = "";
    public DateOnly CheckIn { get; set; }
    public DateOnly CheckOut { get; set; }
    public int? Guests { get; set; }
    public BookingChannel Channel { get; set; }

    /// <summary>What the guest paid.</summary>
    public decimal GrossAmount { get; set; }

    /// <summary>Platform and cleaning fees taken from it.</summary>
    public decimal Fees { get; set; }

    public BookingStatus Status { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// The channel manager's id of the booking; null: it was entered here. A booking with one belongs to its platform:
    /// only the owner's notes change here.
    /// </summary>
    public string? ExternalId { get; set; }

    /// <summary>The last version of the booking that was read, and when the platform made it.</summary>
    public string? RevisionId { get; set; }

    public DateTimeOffset? RevisionAt { get; set; }

    /// <summary>The platform's own name, such as Booking.com.</summary>
    public string? Source { get; set; }

    /// <summary>The platform's number for the booking.</summary>
    public string? ReservationCode { get; set; }

    /// <summary>The currency the platform gave; null: the house's.</summary>
    public string? Currency { get; set; }

    public string? PlatformNotes { get; set; }
    public string? GuestEmail { get; set; }
    public string? GuestPhone { get; set; }

    public int Nights => CheckOut.DayNumber - CheckIn.DayNumber;
}

/// <summary>
/// A long let: one tenant from the day they move in to the day they move out (that night is free again), or with no end.
/// It holds the house's nights as a booking does.
/// </summary>
public sealed class Tenancy
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public string TenantName { get; set; } = "";
    public DateOnly StartsOn { get; set; }

    /// <summary>The day they move out; null: no end is agreed.</summary>
    public DateOnly? EndsOn { get; set; }

    public decimal MonthlyRent { get; set; }
    public decimal? Deposit { get; set; }

    /// <summary>The day of the month the rent is due; in a shorter month, its last day.</summary>
    public int RentDay { get; set; }

    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>What one night costs, or its shortest stay, where that is not the house's usual one.</summary>
public sealed class NightPrice
{
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public DateOnly Night { get; set; }

    /// <summary>Null: the house's usual price.</summary>
    public decimal? Price { get; set; }

    /// <summary>Null: the house's usual shortest stay.</summary>
    public int? MinNights { get; set; }
}

public sealed class MaintenanceTask
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public string Title { get; set; } = "";
    public MaintenanceCategory Category { get; set; }
    public MaintenancePriority Priority { get; set; }
    public DateOnly DueDate { get; set; }
    public MaintenanceStatus Status { get; set; }
    public string? Vendor { get; set; }
    public decimal? EstimatedCost { get; set; }
    public decimal? ActualCost { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public Recurrence Recurrence { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Money in or out of one house. Amounts are positive; <see cref="Kind"/> says which way.</summary>
public sealed class LedgerEntry
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public DateOnly Date { get; set; }
    public LedgerKind Kind { get; set; }
    public LedgerCategory Category { get; set; }
    public decimal Amount { get; set; }
    public string? Description { get; set; }

    /// <summary>Set when a finished maintenance task wrote this entry: its actual cost.</summary>
    public Guid? MaintenanceTaskId { get; set; }

    /// <summary>Set when this is the rent of a tenancy. The entry stays when the tenancy is deleted.</summary>
    public Guid? TenancyId { get; set; }

    /// <summary>The first day of the month whose rent this is.</summary>
    public DateOnly? RentMonth { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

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

    /// <summary>The day everything was last put in the queue, whether or not it had changed.</summary>
    public DateOnly? FullOn { get; set; }

    public DateTimeOffset? LastSentAt { get; set; }
    public DateTimeOffset? LastReceivedAt { get; set; }

    /// <summary>When Channex was last asked for bookings, with or without any.</summary>
    public DateTimeOffset? LastCheckedAt { get; set; }

    public string? SendError { get; set; }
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

    public int Attempts { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
}

/// <summary>
/// An owner's group at the channel manager. The page where accounts are linked shows a group's houses, so each owner
/// has their own: no owner can see another's houses there.
/// </summary>
public sealed class ChannelOwner
{
    public string OwnerId { get; set; } = "";
    public string GroupId { get; set; } = "";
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
    public string GuestName { get; set; } = "";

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
