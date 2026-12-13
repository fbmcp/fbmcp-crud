// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

public sealed record HouseInput(
    string Name,
    string? Address,
    string Postcode,
    PropertyType Type,
    Tenure Tenure,
    int? Bedrooms,
    decimal? PurchasePrice,
    DateOnly? PurchaseDate,
    RentalMode RentalMode,
    decimal? NightlyRate,
    decimal? MonthlyRent,
    string? Notes,
    bool Archived = false,
    string? Neighbourhood = null,
    string? City = null,
    string? Country = null,
    int? Bathrooms = null,
    int? SquareFeet = null,
    int? YearBuilt = null);

/// <param name="PostcodeDistrict">The outward part of the postcode (SW1A for SW1A 1AA): the key into the market data.</param>
/// <param name="Neighbourhood">The part of the city the house is in.</param>
/// <param name="SquareFeet">The internal floor area in square feet.</param>
public sealed record HouseDto(
    Guid Id,
    string Name,
    string Address,
    string Postcode,
    string PostcodeDistrict,
    string? Neighbourhood,
    string? City,
    string? Country,
    PropertyType Type,
    Tenure Tenure,
    int? Bedrooms,
    int? Bathrooms,
    int? SquareFeet,
    int? YearBuilt,
    decimal? PurchasePrice,
    DateOnly? PurchaseDate,
    RentalMode RentalMode,
    decimal? NightlyRate,
    decimal? MonthlyRent,
    string? Notes,
    bool Archived,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record BookingInput(
    string GuestName,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int? Guests,
    BookingChannel Channel,
    decimal GrossAmount,
    decimal Fees,
    BookingStatus Status,
    string? Notes);

public sealed record BookingDto(
    Guid Id,
    Guid HouseId,
    string GuestName,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Nights,
    int? Guests,
    BookingChannel Channel,
    decimal GrossAmount,
    decimal Fees,
    decimal NetAmount,
    BookingStatus Status,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record MaintenanceInput(
    string Title,
    MaintenanceCategory Category,
    MaintenancePriority Priority,
    DateOnly DueDate,
    MaintenanceStatus Status,
    string? Vendor,
    decimal? EstimatedCost,
    decimal? ActualCost,
    DateOnly? CompletedOn,
    Recurrence Recurrence,
    string? Notes);

/// <param name="Overdue">Still open and due before today.</param>
public sealed record MaintenanceDto(
    Guid Id,
    Guid HouseId,
    string Title,
    MaintenanceCategory Category,
    MaintenancePriority Priority,
    DateOnly DueDate,
    MaintenanceStatus Status,
    string? Vendor,
    decimal? EstimatedCost,
    decimal? ActualCost,
    DateOnly? CompletedOn,
    Recurrence Recurrence,
    string? Notes,
    bool Overdue,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <param name="Next">The next task of a recurring one, made because this save marked it done.</param>
public sealed record MaintenanceSaved(MaintenanceDto Task, MaintenanceDto? Next);

public sealed record LedgerInput(
    DateOnly Date,
    LedgerKind Kind,
    LedgerCategory Category,
    decimal Amount,
    string? Description);

/// <param name="MaintenanceTaskId">Set when a finished maintenance task wrote this entry.</param>
public sealed record LedgerDto(
    Guid Id,
    Guid HouseId,
    DateOnly Date,
    LedgerKind Kind,
    LedgerCategory Category,
    decimal Amount,
    string? Description,
    Guid? MaintenanceTaskId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public enum UpcomingKind { CheckIn, CheckOut, Maintenance }

/// <summary>One thing on the timeline: a guest arriving or leaving, or a maintenance task due.</summary>
public sealed record UpcomingItem(
    DateOnly Date,
    UpcomingKind Kind,
    Guid HouseId,
    string HouseName,
    Guid ItemId,
    string Title,
    bool Overdue);

/// <summary>One calendar month. Occupancy is null when no house in scope is a short let.</summary>
public sealed record MonthFigures(string Month, decimal Income, decimal Costs, decimal Net, double? Occupancy);

/// <summary>One house's headline figures, for its card.</summary>
/// <param name="Yield">Net income of the last 12 months over the purchase price; null without a price.</param>
public sealed record HouseFigures(
    Guid Id,
    string Name,
    string Postcode,
    RentalMode RentalMode,
    bool Archived,
    double? OccupancyMonth,
    decimal IncomeMonth,
    decimal IncomeYtd,
    decimal NetYtd,
    decimal Net12m,
    double? Yield,
    int OpenTasks,
    int OverdueTasks,
    UpcomingItem? Next);

/// <summary>
/// The figures of all of a user's active houses, or of one house. Income is confirmed bookings (net of fees, spread
/// over their nights) plus ledger income; costs are ledger expenses. Months run oldest first and end with this one.
/// </summary>
public sealed record PortfolioSummary(
    DateOnly AsOf,
    int HouseCount,
    double? OccupancyMonth,
    double? Occupancy12m,
    decimal IncomeMonth,
    decimal IncomeLastMonth,
    decimal IncomeYtd,
    decimal CostsMonth,
    decimal CostsYtd,
    decimal NetYtd,
    int OverdueTasks,
    int DueSoonTasks,
    int CheckInsWeek,
    IReadOnlyList<MonthFigures> Months,
    IReadOnlyList<UpcomingItem> Upcoming,
    IReadOnlyList<HouseFigures> Houses);

internal static class Mapping
{
    /// <summary>The outward code: "SW1A 1AA" → "SW1A"; without a space, all but the last three characters.</summary>
    public static string District(string postcode)
    {
        string p = postcode.Trim().ToUpperInvariant();
        int space = p.IndexOf(' ', StringComparison.Ordinal);
        if (space > 0)
        {
            return p[..space];
        }
        return p.Length > 4 ? p[..^3] : p;
    }

    public static HouseDto Dto(this House p) => new(
        p.Id, p.Name, p.Address, p.Postcode, District(p.Postcode), p.Neighbourhood, p.City, p.Country, p.Type, p.Tenure,
        p.Bedrooms, p.Bathrooms, p.SquareFeet, p.YearBuilt, p.PurchasePrice,
        p.PurchaseDate, p.RentalMode, p.NightlyRate, p.MonthlyRent, p.Notes, p.Archived, p.CreatedAt, p.UpdatedAt);

    public static BookingDto Dto(this Booking b) => new(
        b.Id, b.HouseId, b.GuestName, b.CheckIn, b.CheckOut, b.Nights, b.Guests, b.Channel, b.GrossAmount, b.Fees,
        b.GrossAmount - b.Fees, b.Status, b.Notes, b.CreatedAt, b.UpdatedAt);

    public static bool IsOpen(this MaintenanceTask t) => t.Status is MaintenanceStatus.Planned or MaintenanceStatus.InProgress;

    public static MaintenanceDto Dto(this MaintenanceTask t, DateOnly today) => new(
        t.Id, t.HouseId, t.Title, t.Category, t.Priority, t.DueDate, t.Status, t.Vendor, t.EstimatedCost, t.ActualCost,
        t.CompletedOn, t.Recurrence, t.Notes, t.IsOpen() && t.DueDate < today, t.CreatedAt, t.UpdatedAt);

    public static LedgerDto Dto(this LedgerEntry e) => new(
        e.Id, e.HouseId, e.Date, e.Kind, e.Category, e.Amount, e.Description, e.MaintenanceTaskId, e.CreatedAt, e.UpdatedAt);

    public static DateOnly Today(this TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
}
