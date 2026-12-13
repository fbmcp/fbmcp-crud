// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Data;

public enum PropertyType { Detached, SemiDetached, Terraced, Flat, Other }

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
    public string Postcode { get; set; } = "";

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

    public int? YearBuilt { get; set; }
    public decimal? PurchasePrice { get; set; }
    public DateOnly? PurchaseDate { get; set; }
    public RentalMode RentalMode { get; set; }

    /// <summary>The usual price of a night, for short lets.</summary>
    public decimal? NightlyRate { get; set; }

    /// <summary>The rent a month, for long lets.</summary>
    public decimal? MonthlyRent { get; set; }

    public string? Notes { get; set; }
    public bool Archived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<Booking> Bookings { get; } = [];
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

    public int Nights => CheckOut.DayNumber - CheckIn.DayNumber;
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

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
