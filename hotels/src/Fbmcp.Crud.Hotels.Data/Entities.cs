// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.Hotels.Data;

/// <summary>A hotel property with its room inventory, currency and operating season.</summary>
public sealed class HotelProperty : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int TotalRooms { get; set; }
    public string Currency { get; set; } = "EUR";
    public DateOnly? SeasonStart { get; set; }
    public DateOnly? SeasonEnd { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public List<HotelBudget> Budgets { get; set; } = [];
    public List<HotelCalendarEvent> Events { get; set; } = [];
}

/// <summary>Monthly budget and KPI targets for a hotel property (Actual vs. Budget).</summary>
public sealed class HotelBudget
{
    public Guid Id { get; set; }
    public Guid PropertyId { get; set; }
    public string Month { get; set; } = ""; // YYYY-MM
    public decimal TargetOccupancy { get; set; }
    public decimal TargetAdr { get; set; }
    public decimal TargetRevPar { get; set; }
    public decimal BudgetRevenue { get; set; }
    public decimal BudgetGop { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public HotelProperty Property { get; set; } = null!;
}

/// <summary>Local events, holidays, out-of-order room blocks or comp-set rate benchmarks.</summary>
public sealed class HotelCalendarEvent
{
    public Guid Id { get; set; }
    public Guid PropertyId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string Title { get; set; } = "";
    public string Category { get; set; } = "event";
    public decimal? CompSetRate { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public HotelProperty Property { get; set; } = null!;
}
