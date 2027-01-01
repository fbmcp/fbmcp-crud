// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>What one night costs, or its shortest stay, where that is not the house's usual one.</summary>
public sealed class NightPrice
{
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public DateOnly Night { get; set; }

    /// <summary>Null: the house's usual price.</summary>
    public decimal? Price { get; set; }

    /// <summary>Null: the house's usual shortest stay.</summary>
    public int? MinNights { get; set; }
}
