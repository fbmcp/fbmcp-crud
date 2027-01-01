// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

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
/// <param name="AddedBy">What the owner calls the coordinator or cleaner who added it; null: the owner, or someone who does not help any more.</param>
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
    string? ReviewTopic,
    string? AddedBy);

/// <param name="Next">The next task of a recurring one, made because this save marked it done.</param>
public sealed record MaintenanceSaved(MaintenanceDto Task, MaintenanceDto? Next);

/// <summary>A remark on a task.</summary>
/// <param name="Author">What the owner calls whoever wrote it; null: the owner, or someone who does not help any more.</param>
/// <param name="Yours">The owner wrote it.</param>
public sealed record TaskNoteDto(Guid Id, string? Author, bool Yours, string Text, DateTimeOffset WrittenAt);

public sealed record TaskNoteInput(string Text);

internal static class MaintenanceMapping
{
    public static bool IsOpen(this MaintenanceTask t) => t.Status is MaintenanceStatus.Planned or MaintenanceStatus.InProgress;

    public static MaintenanceDto Dto(this MaintenanceTask t, DateOnly today, Dictionary<string, string> names) => new(
        t.Id, t.HouseId, t.Title.Text, t.Category, t.Priority, t.DueDate, t.Status, t.Vendor?.Text, t.EstimatedCost, t.ActualCost,
        t.CompletedOn, t.Recurrence, t.Notes?.Text, t.IsOpen() && t.DueDate < today, t.CreatedAt, t.UpdatedAt, t.ReviewTopic,
        t.CreatedBy is { } by ? names.GetValueOrDefault(by) : null);
}
