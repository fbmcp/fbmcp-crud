// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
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
/// <param name="Ownership">Whom the user owns it with: one of the owners that <c>getTeam</c> lists. Null: it is the user's alone.</param>
/// <param name="Manages">The user may delete it and say who owns it too.</param>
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
    DateTimeOffset UpdatedAt,
    Guid? Ownership,
    bool Manages);

internal static class HouseMapping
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

    /// <param name="together">The ids under which the caller owns with others, each with whether they manage it.</param>
    public static HouseDto Dto(this House p, Caller caller, Dictionary<string, bool> together) => new(
        p.Id, p.Name, p.Address, p.Postcode, District(p.Postcode), p.Neighbourhood, p.City, p.Country, p.Type, p.Tenure,
        p.Bedrooms, p.Bathrooms, p.SquareFeet, p.YearBuilt, p.PurchasePrice,
        p.PurchaseDate, p.RentalMode, p.NightlyRate, p.MonthlyRent, p.Notes?.Text, p.Archived,
        p.Currency, p.PlaceId, p.SizeUnit, p.CurrentValue, p.MinNights, p.MaxGuests, p.TimeZone, p.ContactEmail?.Text,
        p.ContactPhone?.Text, p.Latitude, p.Longitude, p.CreatedAt, p.UpdatedAt,
        p.Ownership(caller), !together.TryGetValue(p.OwnerId, out bool manages) || manages);
}
