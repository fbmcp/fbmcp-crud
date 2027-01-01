// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.RealEstate.Data;

public enum PropertyType { Detached, SemiDetached, Terraced, Flat, Other, Villa, Townhouse }

/// <summary>The unit the owner gives the size in. The size itself is always stored in square feet.</summary>
public enum SizeUnit { SquareFeet, SquareMetres }

public enum Tenure { Freehold, Leasehold }

/// <summary>How a house earns: nightly bookings, a monthly tenant, or not at all.</summary>
public enum RentalMode { ShortLet, LongLet, OwnUse }

/// <summary>A house one user owns. Every other row hangs off a house, so the owner check is always this row's.</summary>
public sealed class House : IOwned
{
    public Guid Id { get; set; }

    /// <summary>The owner's Keycloak subject.</summary>
    public string OwnerId { get; set; } = "";

    public string Name { get; set; } = "";
    public string Address { get; set; } = "";

    /// <summary>Empty where addresses have none, such as in Dubai.</summary>
    public string Postcode { get; set; } = "";

    /// <summary>The id of a place in fbmcp-c's place list, such as <c>dubai/marsa-dubai</c>: the key into the market data.</summary>
    public string? PlaceId { get; set; }

    /// <summary>The ISO code all of the house's money is in.</summary>
    public string Currency { get; set; } = "";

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

    public SizeUnit SizeUnit { get; set; }

    public int? YearBuilt { get; set; }
    public decimal? PurchasePrice { get; set; }
    public DateOnly? PurchaseDate { get; set; }

    /// <summary>What the owner thinks it is worth now, or asks for it.</summary>
    public decimal? CurrentValue { get; set; }

    public RentalMode RentalMode { get; set; }

    /// <summary>The usual price of a night, for short lets. <see cref="NightPrice"/> says where a night differs.</summary>
    public decimal? NightlyRate { get; set; }

    /// <summary>The usual shortest stay, in nights.</summary>
    public int? MinNights { get; set; }

    public int? MaxGuests { get; set; }

    /// <summary>An IANA time zone, such as <c>Asia/Dubai</c>.</summary>
    public string? TimeZone { get; set; }

    public Sealed? ContactEmail { get; set; }
    public Sealed? ContactPhone { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>The rent a month, for long lets.</summary>
    public decimal? MonthlyRent { get; set; }

    public Sealed? Notes { get; set; }
    public bool Archived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<Booking> Bookings { get; } = [];
    public List<Tenancy> Tenancies { get; } = [];
    public List<NightPrice> Prices { get; } = [];
    public List<MaintenanceTask> Maintenance { get; } = [];
    public List<LedgerEntry> Ledger { get; } = [];
    public List<HouseFact> Facts { get; } = [];
}
