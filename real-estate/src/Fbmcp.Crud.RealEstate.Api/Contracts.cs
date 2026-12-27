// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

public sealed record HouseInput(
    string Name,
    string? Address,
    string? Postcode,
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
    int? YearBuilt = null,
    string? Currency = null,
    string? PlaceId = null,
    SizeUnit SizeUnit = SizeUnit.SquareFeet,
    decimal? CurrentValue = null,
    int? MinNights = null,
    int? MaxGuests = null,
    string? TimeZone = null,
    string? ContactEmail = null,
    string? ContactPhone = null,
    double? Latitude = null,
    double? Longitude = null);

/// <param name="PostcodeDistrict">The outward part of the postcode (SW1A for SW1A 1AA): empty without one.</param>
/// <param name="PlaceId">A place of fbmcp-c's place list: the key into the market data.</param>
/// <param name="Currency">The ISO code of all the house's money.</param>
/// <param name="SizeUnit">The unit the owner gives the size in; the size is always in square feet here.</param>
/// <param name="CurrentValue">What the owner thinks it is worth now, or asks for it.</param>
/// <param name="Neighbourhood">The part of the city the house is in.</param>
/// <param name="SquareFeet">The internal floor area in square feet.</param>
/// <param name="NightlyRate">The usual price of a night; the prices say where a night differs.</param>
/// <param name="MinNights">The usual shortest stay.</param>
/// <param name="TimeZone">An IANA time zone, such as Asia/Dubai.</param>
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
    string Currency,
    string? PlaceId,
    SizeUnit SizeUnit,
    decimal? CurrentValue,
    int? MinNights,
    int? MaxGuests,
    string? TimeZone,
    string? ContactEmail,
    string? ContactPhone,
    double? Latitude,
    double? Longitude,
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

/// <param name="Source">The platform the booking came from, such as Airbnb. Such a booking changes only there; null: it was entered here.</param>
/// <param name="ReservationCode">The platform's number for it.</param>
/// <param name="Currency">The currency of its money when a platform gave one; null: the house's. In another currency than the house's it is left out of the totals.</param>
/// <param name="DoubleBooked">Whether it shares a night with another booking or a tenancy.</param>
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
    string? Source,
    string? ReservationCode,
    string? Currency,
    bool DoubleBooked,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <param name="Email">As the platform gave it: often an address that forwards to the guest.</param>
/// <param name="Message">What the guest or the platform wrote with the booking.</param>
public sealed record BookingContactDto(string? Email, string? Phone, string? Message);

/// <param name="Available">Whether this installation has a channel manager. Without one no house can be connected.</param>
/// <param name="State">Open: the platforms may sell the house. Closed: it was taken off them. Null: it was never on them.</param>
/// <param name="Ready">Whether an account can be linked now.</param>
/// <param name="Live">Whether its free nights are open there.</param>
/// <param name="Waiting">Whether something still has to be sent.</param>
/// <param name="LastSentAt">When free nights or prices were last sent.</param>
/// <param name="LastReceivedAt">When a booking last came in.</param>
/// <param name="LastCheckedAt">When bookings were last asked for, with or without any.</param>
/// <param name="Error">What went wrong last and still has to be tried again.</param>
/// <param name="Missing">The details the platforms need and the house does not have.</param>
public sealed record ChannelStatusDto(
    bool Available,
    ChannelLinkState? State,
    bool Ready,
    bool Live,
    bool Waiting,
    DateTimeOffset? LastSentAt,
    DateTimeOffset? LastReceivedAt,
    DateTimeOffset? LastCheckedAt,
    string? Error,
    IReadOnlyList<ChannelMissingDto> Missing,
    IReadOnlyList<ChannelAccountDto> Accounts,
    IReadOnlyList<ChannelRequestDto> Requests);

public sealed record ChannelMissingDto(string Field, string Text);

/// <summary>
/// Off: linked, but not switched on. WrongAmount: it must give the payout, or the income is wrong. Reading: the bookings
/// it already had are on their way. Selling: it sells the house.
/// </summary>
public enum ChannelAccountState { Off, WrongAmount, Reading, Selling }

public sealed record ChannelAccountDto(string Id, string Platform, ChannelAccountState State, string? Error);

/// <param name="CheckIn">The nights asked for; null: they could not be read.</param>
/// <param name="Amount">What the owner would get; null: not said.</param>
/// <param name="AnswerBy">When the platform stops waiting; null: it does not say.</param>
/// <param name="Clash">Why it cannot be accepted: what holds these nights here.</param>
public sealed record ChannelRequestDto(
    string Id,
    ChannelRequestKind Kind,
    string GuestName,
    DateOnly? CheckIn,
    DateOnly? CheckOut,
    int? Guests,
    decimal? Amount,
    string? Currency,
    DateTimeOffset? AnswerBy,
    string? Clash);

public enum DeclineReason { DatesNotAvailable, NotAGoodFit, WaitingForBetterReservation, NotComfortable }

/// <param name="Reason">Why not, for a request to book. The platform is told; absent: not comfortable with it.</param>
/// <param name="Message">What the guest reads with a no.</param>
public sealed record ChannelAnswerInput(bool Accept, DeclineReason? Reason = null, string? Message = null);

/// <param name="Url">Opens once, within 15 minutes.</param>
public sealed record ChannelPageDto(Uri Url);

public enum StayKind { Booking, Tenancy }

/// <summary>A guest or a tenant, with the stay that is theirs. <c>To</c> is null while a tenancy has no end.</summary>
public sealed record PersonDto(Guid Id, StayKind Kind, Guid HouseId, string Name, DateOnly From, DateOnly? To, bool Cancelled);

/// <param name="To">The day it ends, which is free again; null: no end is agreed.</param>
/// <param name="Source">The platform a booking came from; null: it was entered here.</param>
public sealed record CalendarStayDto(
    Guid Id, StayKind Kind, string Name, DateOnly From, DateOnly? To, bool Tentative, BookingChannel? Channel, string? Source, bool DoubleBooked);

/// <summary>A house and who holds its nights. Cancelled bookings hold none and are left out.</summary>
public sealed record CalendarHouseDto(Guid Id, string Name, RentalMode RentalMode, IReadOnlyList<CalendarStayDto> Stays);

/// <param name="EndsOn">The day the tenant moves out; null: no end is agreed.</param>
/// <param name="RentDay">The day of the month the rent is due; in a shorter month, its last day.</param>
public sealed record TenancyInput(
    string TenantName,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    decimal MonthlyRent,
    decimal? Deposit,
    int RentDay,
    string? Notes);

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
    IReadOnlyList<RentDto> Rents,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <param name="DueOn">Which rent: its due day, as the tenancy lists it.</param>
/// <param name="PaidOn">Absent: today.</param>
/// <param name="Amount">Absent: the monthly rent.</param>
public sealed record RentPaidInput(DateOnly DueOn, DateOnly? PaidOn = null, decimal? Amount = null);

/// <summary>Which nights of a range a price is for. The weekend's nights are Friday's and Saturday's.</summary>
public enum NightsOfWeek { All, Weekend, Weekdays }

/// <summary>A price, a shortest stay, or both, for the nights of a range. What is null stays as it is.</summary>
/// <param name="From">The first night.</param>
/// <param name="To">The last night, included.</param>
/// <param name="Reset">Takes the nights back to the house's usual price and shortest stay first.</param>
public sealed record PricesInput(DateOnly From, DateOnly To, NightsOfWeek Nights, decimal? Price, int? MinNights, bool Reset = false);

/// <summary>What one night costs.</summary>
/// <param name="Price">Null when the house has no usual price and the night has none of its own.</param>
/// <param name="Own">The night has a price or a shortest stay of its own.</param>
public sealed record NightDto(DateOnly Night, decimal? Price, int MinNights, bool Own);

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
    string? Notes,
    string? ReviewTopic = null);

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
    DateTimeOffset UpdatedAt,
    string? ReviewTopic);

/// <param name="Next">The next task of a recurring one, made because this save marked it done.</param>
public sealed record MaintenanceSaved(MaintenanceDto Task, MaintenanceDto? Next);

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
        p.PurchaseDate, p.RentalMode, p.NightlyRate, p.MonthlyRent, p.Notes, p.Archived,
        p.Currency, p.PlaceId, p.SizeUnit, p.CurrentValue, p.MinNights, p.MaxGuests, p.TimeZone, p.ContactEmail,
        p.ContactPhone, p.Latitude, p.Longitude, p.CreatedAt, p.UpdatedAt);

    public static BookingDto Dto(this Booking b, bool doubleBooked = false) => new(
        b.Id, b.HouseId, b.GuestName, b.CheckIn, b.CheckOut, b.Nights, b.Guests, b.Channel, b.GrossAmount, b.Fees,
        b.GrossAmount - b.Fees, b.Status, b.Notes, b.Source, b.ReservationCode, b.Currency, doubleBooked,
        b.CreatedAt, b.UpdatedAt);

    public static bool IsOpen(this MaintenanceTask t) => t.Status is MaintenanceStatus.Planned or MaintenanceStatus.InProgress;

    public static MaintenanceDto Dto(this MaintenanceTask t, DateOnly today) => new(
        t.Id, t.HouseId, t.Title, t.Category, t.Priority, t.DueDate, t.Status, t.Vendor, t.EstimatedCost, t.ActualCost,
        t.CompletedOn, t.Recurrence, t.Notes, t.IsOpen() && t.DueDate < today, t.CreatedAt, t.UpdatedAt, t.ReviewTopic);

    public static LedgerDto Dto(this LedgerEntry e) => new(
        e.Id, e.HouseId, e.Date, e.Kind, e.Category, e.Amount, e.Description, e.MaintenanceTaskId, e.TenancyId, e.CreatedAt, e.UpdatedAt);

    /// <summary>What a booking of at least one night earns a night. Money in another currency than the house's is not added up.</summary>
    public static decimal PerNight(this Booking b, House h) =>
        b.Currency is null || b.Currency == h.Currency ? (b.GrossAmount - b.Fees) / b.Nights : 0m;

    public static DateOnly Today(this TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
}
