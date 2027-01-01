// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Data;

public enum LedgerKind { Income, Expense }

/// <summary>
/// What a ledger entry is for. There is no "booking" category: confirmed bookings count as income by themselves,
/// so a booking's payout must not be entered again.
/// </summary>
public enum LedgerCategory { Rent, Mortgage, Tax, Insurance, Utilities, Maintenance, Management, Furnishing, Other }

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
    public Sealed? Description { get; set; }

    /// <summary>Set when a finished maintenance task wrote this entry: its actual cost.</summary>
    public Guid? MaintenanceTaskId { get; set; }

    /// <summary>Set when this is the rent of a tenancy. The entry stays when the tenancy is deleted.</summary>
    public Guid? TenancyId { get; set; }

    /// <summary>The first day of the month whose rent this is.</summary>
    public DateOnly? RentMonth { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
