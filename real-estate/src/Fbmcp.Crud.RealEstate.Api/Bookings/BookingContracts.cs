// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

/// <param name="Contact">Absent: the contact details stay as they are. A platform's booking keeps the platform's.</param>
public sealed record BookingInput(
    string GuestName,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int? Guests,
    BookingChannel Channel,
    decimal GrossAmount,
    decimal Fees,
    BookingStatus Status,
    string? Notes,
    StayContactInput? Contact = null);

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
    bool Forgotten,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal static class BookingMapping
{
    public static BookingDto Dto(this Booking b, bool doubleBooked = false) => new(
        b.Id, b.HouseId, b.Guest, b.CheckIn, b.CheckOut, b.Nights, b.Guests, b.Channel, b.GrossAmount, b.Fees,
        b.GrossAmount - b.Fees, b.Status, b.Notes?.Text, b.Source, b.ReservationCode?.Text, b.Currency, doubleBooked, b.ForgottenAt is not null,
        b.CreatedAt, b.UpdatedAt);

    /// <summary>What a booking of at least one night earns a night. Money in another currency than the house's is not added up.</summary>
    public static decimal PerNight(this Booking b, House h) =>
        b.Currency is null || b.Currency == h.Currency ? (b.GrossAmount - b.Fees) / b.Nights : 0m;
}
