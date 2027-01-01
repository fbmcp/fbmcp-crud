// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

public sealed record LedgerInput(
    DateOnly Date,
    LedgerKind Kind,
    LedgerCategory Category,
    decimal Amount,
    string? Description);

/// <param name="MaintenanceTaskId">Set when a finished maintenance task wrote this entry.</param>
/// <param name="TenancyId">Set when this is the rent of a tenancy.</param>
public sealed record LedgerDto(
    Guid Id,
    Guid HouseId,
    DateOnly Date,
    LedgerKind Kind,
    LedgerCategory Category,
    decimal Amount,
    string? Description,
    Guid? MaintenanceTaskId,
    Guid? TenancyId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal static class LedgerMapping
{
    public static LedgerDto Dto(this LedgerEntry e) => new(
        e.Id, e.HouseId, e.Date, e.Kind, e.Category, e.Amount, e.Description?.Text, e.MaintenanceTaskId, e.TenancyId, e.CreatedAt, e.UpdatedAt);
}
