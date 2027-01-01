// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// What follows from a task by itself. It is the same whether the owner saves the task or a coordinator marked it done, who
/// may not see its costs: then <see cref="TeamWork"/> does it a moment later.
/// </summary>
internal static class FinishedTasks
{
    /// <summary>Brings the task's ledger expense in line and makes the next one of a recurring task. The caller saves.</summary>
    /// <param name="wasDone">The task was done before, and all this was made then.</param>
    public static async Task<MaintenanceTask?> FollowAsync(this RealEstateDbContext db, MaintenanceTask t, bool wasDone, DateTimeOffset now, CancellationToken ct)
    {
        // The ledger expense of a finished task follows the task: its cost, its day, its title.
        LedgerEntry? linked = await db.Ledger.FirstOrDefaultAsync(e => e.MaintenanceTaskId == t.Id, ct);
        if (t.Status == MaintenanceStatus.Done && t.ActualCost is > 0m)
        {
            if (linked is null)
            {
                linked = new LedgerEntry
                {
                    Id = Guid.CreateVersion7(),
                    HouseId = t.HouseId,
                    MaintenanceTaskId = t.Id,
                    CreatedAt = now,
                    Kind = LedgerKind.Expense,
                    Category = LedgerCategory.Maintenance,
                };
                db.Ledger.Add(linked);
            }
            linked.Date = t.CompletedOn!.Value;
            linked.Amount = t.ActualCost.Value;
            linked.Description = t.Title.Text.Length > 400 ? t.Title.Text[..400] : t.Title.Text;
            linked.UpdatedAt = now;
        }
        else if (linked is not null)
        {
            db.Ledger.Remove(linked);
        }

        t.FollowUp = false;

        MaintenanceTask? next = null;
        if (!wasDone && t.Status == MaintenanceStatus.Done && t.Recurrence != Recurrence.None)
        {
            next = new MaintenanceTask
            {
                Id = Guid.CreateVersion7(),
                HouseId = t.HouseId,
                Title = t.Title,
                Category = t.Category,
                Priority = t.Priority,
                DueDate = NextDue(t.DueDate, t.Recurrence, t.CompletedOn!.Value),
                Status = MaintenanceStatus.Planned,
                Vendor = t.Vendor,
                EstimatedCost = t.EstimatedCost,
                Recurrence = t.Recurrence,
                Notes = t.Notes,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Maintenance.Add(next);
        }
        return next;
    }

    /// <summary>The first due day after <paramref name="done"/>, stepping from the old due day.</summary>
    internal static DateOnly NextDue(DateOnly due, Recurrence r, DateOnly done)
    {
        DateOnly next = Step(due, r);
        while (next <= done)
        {
            next = Step(next, r);
        }
        return next;
    }

    private static DateOnly Step(DateOnly d, Recurrence r) => r switch
    {
        Recurrence.Monthly => d.AddMonths(1),
        Recurrence.Quarterly => d.AddMonths(3),
        Recurrence.Yearly => d.AddYears(1),
        _ => throw new ArgumentOutOfRangeException(nameof(r)),
    };
}
