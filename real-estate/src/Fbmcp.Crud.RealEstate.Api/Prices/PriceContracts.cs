// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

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
