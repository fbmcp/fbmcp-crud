// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// Who may be told what the owner wrote about a house. Booked: only guests with a confirmed booking and tenants; it
/// comes first, so what does not say is kept from everyone else.
/// </summary>
public enum FactAudience { Booked, Anyone }

/// <summary>Something guests and tenants should know about a house, in the owner's own words.</summary>
public sealed class HouseFact
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }

    /// <summary>The fact, or the answer to <see cref="Question"/>.</summary>
    public Sealed Text { get; set; } = "";

    public Sealed? Question { get; set; }

    /// <summary>What to watch out for, or when it does not hold.</summary>
    public Sealed? Caveat { get; set; }

    public Sealed? Topic { get; set; }
    public FactAudience Audience { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
