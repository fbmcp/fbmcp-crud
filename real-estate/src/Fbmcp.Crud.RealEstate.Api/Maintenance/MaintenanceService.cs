// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The maintenance of one house. Marking a task done does two things by itself:
/// its actual cost becomes a ledger expense (kept in step with the task), and a recurring task gets its next one.
/// </summary>
internal sealed class MaintenanceService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    /// <summary>The most remarks on one task, and the most characters of one.</summary>
    public const int MaxNotes = 200, MaxNote = 2000;

    public async Task<Outcome<PageOf<MaintenanceDto>>> ListAsync(Caller caller, Guid houseId, bool? open, int? page, int? pageSize, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ReadTasks, ct))
        {
            return Outcome.Missing;
        }
        IQueryable<MaintenanceTask> q = db.Maintenance.AsNoTracking().Where(t => t.HouseId == houseId);
        if (open == true)
        {
            q = q.Where(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress);
        }
        (List<MaintenanceTask> rows, int total) = await q
            .OrderBy(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress ? 0 : 1)
            .ThenBy(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress ? t.DueDate : (DateOnly?)null)
            .ThenByDescending(t => t.DueDate).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).PageAsync(page, pageSize, ct);
        DateOnly today = time.Today();
        Dictionary<string, string> names = await db.NamesAsync(caller, ct);
        return new PageOf<MaintenanceDto>([.. rows.Select(t => t.Dto(today, names))], total);
    }

    public async Task<Outcome<MaintenanceSaved>> CreateAsync(Caller caller, Guid houseId, MaintenanceInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeTasks, ct))
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        var t = new MaintenanceTask { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        db.Maintenance.Add(t);
        MaintenanceSaved saved = await Save(caller, t, body, wasDone: false, now, ct);
        return saved;
    }

    public async Task<Outcome<MaintenanceSaved>> UpdateAsync(Caller caller, Guid houseId, Guid id, MaintenanceInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // Locked, so that what follows from a task that a coordinator marked done is not made twice.
        await db.Database.ExecuteSqlAsync($"SELECT FROM maintenance_tasks WHERE id = {id} FOR UPDATE", ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeTasks, ct)
            || await db.Maintenance.FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return Outcome.Missing;
        }
        MaintenanceSaved saved = await Save(caller, t, body, t.Status == MaintenanceStatus.Done && !t.FollowUp, time.GetUtcNow(), ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeTasks, ct))
        {
            return Outcome.Missing;
        }
        int n = await db.Maintenance.Where(t => t.Id == id && t.HouseId == houseId).ExecuteDeleteAsync(ct);
        if (n == 0)
        {
            return Outcome.Missing;
        }
        await db.Ledger.Where(e => e.MaintenanceTaskId == id && e.HouseId == houseId).ExecuteDeleteAsync(ct);
        return Outcome.Done;
    }

    public async Task<Outcome<List<TaskNoteDto>>> NotesAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct)
    {
        if (!await HasTaskAsync(caller, houseId, id, HouseAction.ReadTasks, ct))
        {
            return Outcome.Missing;
        }
        Dictionary<string, string> names = await db.NamesAsync(caller, ct);
        return (await db.TaskNotes.AsNoTracking().Where(n => n.TaskId == id).OrderBy(n => n.WrittenAt).ThenBy(n => n.Id).ToListAsync(ct)).Select(n => Dto(n, caller, names)).ToList();
    }

    public async Task<Outcome<TaskNoteDto>> AddNoteAsync(Caller caller, Guid houseId, Guid id, TaskNoteInput body, CancellationToken ct)
    {
        Checks checks = new Checks().Required("text", body.Text, MaxNote);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await HasTaskAsync(caller, houseId, id, HouseAction.ChangeTasks, ct))
        {
            return Outcome.Missing;
        }
        if (await db.TaskNotes.CountAsync(n => n.TaskId == id, ct) >= MaxNotes)
        {
            return Outcome.Refused($"A task can have {MaxNotes} notes.");
        }
        var n = new TaskNote { Id = Guid.CreateVersion7(), HouseId = houseId, TaskId = id, AuthorId = caller.Id, Text = body.Text.Trim(), WrittenAt = time.GetUtcNow() };
        db.TaskNotes.Add(n);
        await db.SaveChangesAsync(ct);
        return Dto(n, caller, []);
    }

    private async Task<bool> HasTaskAsync(Caller caller, Guid houseId, Guid id, HouseAction action, CancellationToken ct) =>
        await access.MayAsync(caller, houseId, action, ct) && await db.Maintenance.AnyAsync(t => t.Id == id && t.HouseId == houseId, ct);

    private static TaskNoteDto Dto(TaskNote n, Caller caller, Dictionary<string, string> names) =>
        new(n.Id, names.GetValueOrDefault(n.AuthorId), n.AuthorId == caller.Id, n.Text.Text, n.WrittenAt);

    private async Task<MaintenanceSaved> Save(Caller caller, MaintenanceTask t, MaintenanceInput i, bool wasDone, DateTimeOffset now, CancellationToken ct)
    {
        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        t.Title = i.Title.Trim();
        t.Category = i.Category;
        t.Priority = i.Priority;
        t.DueDate = i.DueDate;
        t.Status = i.Status;
        t.Vendor = string.IsNullOrWhiteSpace(i.Vendor) ? null : i.Vendor.Trim();
        t.EstimatedCost = i.EstimatedCost;
        t.ActualCost = i.ActualCost;
        t.CompletedOn = i.Status == MaintenanceStatus.Done ? i.CompletedOn ?? today : null;
        t.Recurrence = i.Recurrence;
        // A form that does not know of it must not take it off.
        t.ReviewTopic = ReviewTopics.Clean(i.ReviewTopic) ?? t.ReviewTopic;
        t.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;
        t.UpdatedAt = now;

        MaintenanceTask? next = await db.FollowAsync(t, wasDone, now, ct);
        await db.SaveChangesAsync(ct);
        Dictionary<string, string> names = await db.NamesAsync(caller, ct);
        return new MaintenanceSaved(t.Dto(today, names), next?.Dto(today, names));
    }

    private static Checks Check(MaintenanceInput i) => new Checks()
        .Required("title", i.Title, 200)
        .Defined("category", i.Category)
        .Defined("priority", i.Priority)
        .Defined("status", i.Status)
        .Defined("recurrence", i.Recurrence)
        .MaxLength("vendor", i.Vendor, 200)
        .Range("estimatedCost", i.EstimatedCost, 0m, 100_000_000m)
        .Range("actualCost", i.ActualCost, 0m, 100_000_000m)
        .MaxLength("notes", i.Notes, 4000)
        .MaxLength("reviewTopic", i.ReviewTopic, ReviewTopics.MaxLength);
}
