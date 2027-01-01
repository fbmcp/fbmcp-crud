// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

/// <param name="EndsOn">The day the tenant moves out; null: no end is agreed.</param>
/// <param name="RentDay">The day of the month the rent is due; in a shorter month, its last day.</param>
/// <param name="Contact">Absent: the contact details stay as they are.</param>
public sealed record TenancyInput(
    string TenantName,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    decimal MonthlyRent,
    decimal? Deposit,
    int RentDay,
    string? Notes,
    StayContactInput? Contact = null);

/// <summary>One month's rent of a tenancy.</summary>
/// <param name="Amount">What was paid, or the monthly rent while it is not.</param>
/// <param name="PaidOn">Null: not paid.</param>
/// <param name="Overdue">Not paid and due before today.</param>
public sealed record RentDto(DateOnly DueOn, decimal Amount, DateOnly? PaidOn, bool Overdue);

/// <param name="Rents">
/// Oldest first, from the month the tenancy was entered here, up to the first one that is still to come and not paid.
/// </param>
public sealed record TenancyDto(
    Guid Id,
    Guid HouseId,
    string TenantName,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    decimal MonthlyRent,
    decimal? Deposit,
    int RentDay,
    string? Notes,
    bool Forgotten,
    IReadOnlyList<RentDto> Rents,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <param name="DueOn">Which rent: its due day, as the tenancy lists it.</param>
/// <param name="PaidOn">Absent: today.</param>
/// <param name="Amount">Absent: the monthly rent.</param>
public sealed record RentPaidInput(DateOnly DueOn, DateOnly? PaidOn = null, decimal? Amount = null);
