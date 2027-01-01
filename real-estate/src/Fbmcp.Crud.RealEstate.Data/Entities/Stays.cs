// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Data;

public enum BookingChannel { Direct, Airbnb, Booking, Vrbo, Other }

/// <summary>Only confirmed bookings count as revenue; tentative ones still block the dates.</summary>
public enum BookingStatus { Tentative, Confirmed, Cancelled }

/// <summary>What a booking and a tenancy have in common: someone who stays.</summary>
public interface IStay
{
    Guid Id { get; }
    Guid HouseId { get; }
    Guid PersonId { get; set; }

    /// <summary>What a guest gives to say which stay is theirs, such as "K7MD-2RXP". It never changes.</summary>
    string Code { get; set; }

    /// <summary>Null: it arrived while personal details could not be stored, and is read again.</summary>
    string? PersonName { get; }
    string? Phone { get; }

    /// <summary>The email when it is the person's own; null when a platform gave it, because that one may only forward.</summary>
    string? OwnEmail { get; }

    /// <summary>
    /// When everything about the person was deleted from it; null: it was not. The nights and the money stay. The database
    /// lets no details of a person in again, whoever saves them.
    /// </summary>
    DateTimeOffset? ForgottenAt { get; }

    /// <summary>Takes out what the database would not store in a stay whose person was deleted.</summary>
    void Clear();
}

/// <summary>A stay: check-in day to check-out day (the check-out night is not booked).</summary>
public sealed class Booking : IStay
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public Guid PersonId { get; set; }
    public string Code { get; set; } = "";

    /// <summary>Null: the booking arrived while personal details could not be stored. It is read again until it has them.</summary>
    public Sealed? GuestName { get; set; }

    public DateOnly CheckIn { get; set; }
    public DateOnly CheckOut { get; set; }
    public int? Guests { get; set; }
    public BookingChannel Channel { get; set; }

    /// <summary>What the guest paid.</summary>
    public decimal GrossAmount { get; set; }

    /// <summary>Platform and cleaning fees taken from it.</summary>
    public decimal Fees { get; set; }

    public BookingStatus Status { get; set; }
    public Sealed? Notes { get; set; }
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
    public Sealed? ReservationCode { get; set; }

    /// <summary>The currency the platform gave; null: the house's.</summary>
    public string? Currency { get; set; }

    public Sealed? PlatformNotes { get; set; }
    public Sealed? GuestEmail { get; set; }
    public Sealed? GuestPhone { get; set; }

    public DateTimeOffset? ForgottenAt { get; set; }

    /// <summary>The guest's name, or a word in its place.</summary>
    public string Guest => GuestName?.Text ?? "Guest";

    public int Nights => CheckOut.DayNumber - CheckIn.DayNumber;

    string? IStay.PersonName => GuestName?.Text;
    string? IStay.Phone => GuestPhone?.Text;
    string? IStay.OwnEmail => ExternalId is null ? GuestEmail?.Text : null;

    public void Clear() => GuestName = GuestEmail = GuestPhone = ReservationCode = PlatformNotes = Notes = null;
}

/// <summary>
/// A long let: one tenant from the day they move in to the day they move out (that night is free again), or with no end.
/// It holds the house's nights as a booking does.
/// </summary>
public sealed class Tenancy : IStay
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public Guid PersonId { get; set; }
    public string Code { get; set; } = "";

    /// <summary>Null only after the tenant was deleted.</summary>
    public Sealed? TenantName { get; set; }

    public Sealed? TenantEmail { get; set; }
    public Sealed? TenantPhone { get; set; }
    public DateOnly StartsOn { get; set; }

    /// <summary>The day they move out; null: no end is agreed.</summary>
    public DateOnly? EndsOn { get; set; }

    public decimal MonthlyRent { get; set; }
    public decimal? Deposit { get; set; }

    /// <summary>The day of the month the rent is due; in a shorter month, its last day.</summary>
    public int RentDay { get; set; }

    public Sealed? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? ForgottenAt { get; set; }

    /// <summary>The tenant's name, or a word in its place.</summary>
    public string Tenant => TenantName?.Text ?? "Tenant";

    string? IStay.PersonName => TenantName?.Text;
    string? IStay.Phone => TenantPhone?.Text;
    string? IStay.OwnEmail => TenantEmail?.Text;

    public void Clear() => TenantName = TenantEmail = TenantPhone = Notes = null;
}
