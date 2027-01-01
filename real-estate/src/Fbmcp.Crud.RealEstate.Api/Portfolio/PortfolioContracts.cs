// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

/// <param name="To">The day it ends, which is free again; null: no end is agreed.</param>
/// <param name="Source">The platform a booking came from; null: it was entered here.</param>
public sealed record CalendarStayDto(
    Guid Id, StayKind Kind, string Name, DateOnly From, DateOnly? To, bool Tentative, BookingChannel? Channel, string? Source, bool DoubleBooked);

/// <summary>A house and who holds its nights. Cancelled bookings hold none and are left out.</summary>
public sealed record CalendarHouseDto(Guid Id, string Name, RentalMode RentalMode, IReadOnlyList<CalendarStayDto> Stays);

public enum UpcomingKind { CheckIn, CheckOut, Maintenance, MoveIn, MoveOut, Rent }

/// <summary>One thing on the timeline: a guest or tenant arriving or leaving, a rent or a maintenance task due.</summary>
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

/// <summary>The money of the houses in one currency.</summary>
/// <param name="IncomeParts">What the income is made of, the largest first.</param>
/// <param name="CostParts">What the costs are made of, the largest first.</param>
public sealed record CurrencyMoney(
    string Currency,
    decimal Income,
    decimal Costs,
    decimal Net,
    IReadOnlyList<MonthFigures> Months,
    IReadOnlyList<MoneyPart> IncomeParts,
    IReadOnlyList<MoneyPart> CostParts,
    IReadOnlyList<HouseMoney> Houses);

/// <param name="Category">Null: bookings.</param>
public sealed record MoneyPart(LedgerCategory? Category, decimal Amount);

public sealed record HouseMoney(Guid Id, string Name, decimal Income, decimal Costs, decimal Net);

/// <summary>
/// What a purchase earned over the last 12 full months, before the mortgage: how a house was paid for says nothing about
/// how well it does. The amounts are of the houses that have a return, never of the others.
/// </summary>
/// <param name="Costs">All ledger costs but the mortgage.</param>
/// <param name="Net">Income less costs.</param>
/// <param name="Rate">Net over the purchase price.</param>
/// <param name="Mortgage">What was paid on the mortgage. It is not in the costs.</param>
/// <param name="Houses">How many houses these figures are of.</param>
public sealed record RoiFigures(
    decimal Income, decimal Costs, decimal Net, decimal PurchasePrice, double Rate, decimal Mortgage, int Houses);

/// <summary>One house's headline figures, for its card.</summary>
/// <param name="Roi">Null when the owner's records do not give one; see <see cref="PortfolioSummary"/>.</param>
/// <param name="Requests">Guests at the platforms who wait for an answer.</param>
/// <param name="DoubleBookings">Nights to come, or stays now, that two guests hold: how many bookings are part of it.</param>
/// <param name="ChannelProblem">Something with the platforms needs the owner or keeps failing.</param>
/// <param name="UrgentReviews">Reviews of the last 30 days that tell of a danger the owner has not dealt with.</param>
/// <param name="ReviewProblems">What guests keep complaining about and no open task is for, the most complaints first.</param>
/// <param name="RepliesReady">Replies to reviews that wait to be read and posted.</param>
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
    RoiFigures? Roi,
    int OpenTasks,
    int OverdueTasks,
    UpcomingItem? Next,
    string Currency,
    string? PlaceId,
    int Requests,
    int DoubleBookings,
    bool ChannelProblem,
    int UrgentReviews,
    IReadOnlyList<string> ReviewProblems,
    int RepliesReady);

/// <summary>
/// The figures of all of a user's active houses, or of one house. Income is confirmed bookings (net of fees, spread
/// over their nights) plus ledger income; costs are ledger expenses. Months run oldest first and end with this one.
/// Money of two currencies is never added up: the money figures and the months are of the houses in <c>Currency</c>.
/// </summary>
/// <param name="Currencies">The currencies of the houses in scope, the one with the most houses first.</param>
/// <param name="Roi">
/// Of the let houses in <c>Currency</c> with a purchase price, income, and records that cover the last 12 full months.
/// Null when there are none: these details are optional, so nothing says that they are missing.
/// </param>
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
    IReadOnlyList<HouseFigures> Houses,
    string? Currency,
    IReadOnlyList<string> Currencies,
    RoiFigures? Roi);
