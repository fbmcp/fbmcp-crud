// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Data;

public enum MaintenanceCategory { Repair, Inspection, Cleaning, Garden, Safety, Renovation, Other }

public enum MaintenancePriority { Low, Normal, High, Urgent }

public enum MaintenanceStatus { Planned, InProgress, Done, Cancelled }

/// <summary>A recurring task gets its next one when it is marked done.</summary>
public enum Recurrence { None, Monthly, Quarterly, Yearly }

public sealed class MaintenanceTask
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public Sealed Title { get; set; } = "";
    public MaintenanceCategory Category { get; set; }
    public MaintenancePriority Priority { get; set; }
    public DateOnly DueDate { get; set; }
    public MaintenanceStatus Status { get; set; }
    public Sealed? Vendor { get; set; }
    public decimal? EstimatedCost { get; set; }
    public decimal? ActualCost { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public Recurrence Recurrence { get; set; }

    /// <summary>
    /// What guests complained about, when the task is for that. Once it is done, only complaints written later count.
    /// </summary>
    public string? ReviewTopic { get; set; }

    public Sealed? Notes { get; set; }

    /// <summary>The Keycloak subject of a coordinator or cleaner who added it; null: the owner did.</summary>
    public string? CreatedBy { get; set; }

    /// <summary>A coordinator marked it done. Its next task and its expense are still to be made.</summary>
    public bool FollowUp { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
