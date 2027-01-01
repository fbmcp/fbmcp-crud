// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The tasks at the houses that the caller coordinates, and the problems that anyone who helps reports. Nothing here knows
/// of a cost: what follows from a finished task, <see cref="TeamWork"/> does.
/// </summary>
internal sealed class AssignedTaskService(TeamDbContext db, TeamAccess access, TimeProvider time)
{
    public async Task<Outcome<PageOf<AssignedTaskDto>>> ListAsync(Caller caller, bool? open, int? page, int? pageSize, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks;
        }
        IEnumerable<Guid> may = (await access.HousesAsync(caller, TeamAction.ReadTasks, ct)).Keys;
        IQueryable<TeamTask> q = db.Tasks.AsNoTracking().Where(t => may.Contains(t.HouseId));
        if (open == true)
        {
            q = q.Where(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress);
        }
        (List<TeamTask> rows, int total) = await q
            .OrderBy(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress ? 0 : 1)
            .ThenBy(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress ? t.DueDate : (DateOnly?)null)
            .ThenByDescending(t => t.DueDate).ThenBy(t => t.Id).PageAsync(page, pageSize, ct);
        return new PageOf<AssignedTaskDto>([.. rows.Select(t => Dto(t, caller))], total);
    }

    public async Task<Outcome<AssignedTaskDto>> AddAsync(Caller caller, Guid houseId, AssignedTaskInput body, CancellationToken ct)
    {
        Checks checks = new Checks()
            .Required("title", body.Title, 200)
            .Defined("category", body.Category)
            .Defined("priority", body.Priority)
            .MaxLength("vendor", body.Vendor, 200)
            .MaxLength("notes", body.Notes, 4000);
        if (!checks.Ok)
        {
            return checks;
        }
        return await access.FindAsync(caller, houseId, TeamAction.WorkOnTasks, ct) is not { } member
            ? Outcome.Missing
            : Dto(await SaveAsync(caller, member, body, ct), caller);
    }

    /// <summary>Tells the owner that something is broken or missing.</summary>
    public async Task<Outcome<Done>> ReportAsync(Caller caller, Guid houseId, ProblemInput body, CancellationToken ct)
    {
        Checks checks = new Checks().Required("title", body.Title, 200).MaxLength("notes", body.Notes, 4000);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await access.FindAsync(caller, houseId, TeamAction.ReportProblem, ct) is not { } member)
        {
            return Outcome.Missing;
        }
        string? zone = await access.ZoneAsync(houseId, ct);
        await SaveAsync(caller, member, new AssignedTaskInput(
            body.Title, MaintenanceCategory.Repair, body.Urgent ? MaintenancePriority.Urgent : MaintenancePriority.Normal, time.TodayAt(zone), null, body.Notes), ct);
        return Outcome.Done;
    }

    public async Task<Outcome<Done>> FinishAsync(Caller caller, Guid id, CancellationToken ct)
    {
        if (await MayAsync(caller, id, TeamAction.WorkOnTasks, ct) is not { } member)
        {
            return Outcome.Missing;
        }
        string? zone = await access.ZoneAsync(member.HouseId, ct);
        DateTimeOffset now = time.GetUtcNow();
        DateOnly today = time.TodayAt(zone);
        return await db.Tasks.Where(t => t.Id == id && (t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, MaintenanceStatus.Done).SetProperty(t => t.CompletedOn, today)
                .SetProperty(t => t.FollowUp, true).SetProperty(t => t.UpdatedAt, now), ct) == 1
            ? Outcome.Done
            : Outcome.Refused("This task is not open any more.");
    }

    public async Task<Outcome<List<AssignedNoteDto>>> NotesAsync(Caller caller, Guid id, CancellationToken ct)
    {
        if (await MayAsync(caller, id, TeamAction.ReadTasks, ct) is null)
        {
            return Outcome.Missing;
        }
        List<TeamTaskNote> notes = await db.TaskNotes.AsNoTracking().Where(n => n.TaskId == id).OrderBy(n => n.WrittenAt).ThenBy(n => n.Id).ToListAsync(ct);
        // A task has one owner, who can be several people.
        List<string> owners = notes.Count == 0 ? [] : await db.CoOwners.OwnedBy(notes[0].OwnerId).Select(c => c.UserId).ToListAsync(ct);
        return notes.Select(n => Dto(n, caller, owners.Contains(n.AuthorId))).ToList();
    }

    public async Task<Outcome<AssignedNoteDto>> AddNoteAsync(Caller caller, Guid id, TaskNoteInput body, CancellationToken ct)
    {
        Checks checks = new Checks().Required("text", body.Text, MaintenanceService.MaxNote);
        if (!checks.Ok)
        {
            return checks;
        }
        if (await MayAsync(caller, id, TeamAction.WorkOnTasks, ct) is not { } member)
        {
            return Outcome.Missing;
        }
        if (await db.TaskNotes.CountAsync(n => n.TaskId == id, ct) >= MaintenanceService.MaxNotes)
        {
            return Outcome.Refused($"A task can have {MaintenanceService.MaxNotes} notes.");
        }
        var n = new TeamTaskNote
        {
            Id = Guid.CreateVersion7(),
            HouseId = member.HouseId,
            OwnerId = member.OwnerId,
            TaskId = id,
            AuthorId = caller.Id,
            Text = body.Text.Trim(),
            WrittenAt = time.GetUtcNow(),
        };
        db.TaskNotes.Add(n);
        await db.SaveChangesAsync(ct);
        return Dto(n, caller, byOwner: false);
    }

    private async Task<TeamMember?> MayAsync(Caller caller, Guid task, TeamAction action, CancellationToken ct) =>
        await db.Tasks.Where(t => t.Id == task).Select(t => (Guid?)t.HouseId).FirstOrDefaultAsync(ct) is { } house ? await access.FindAsync(caller, house, action, ct) : null;

    private async Task<TeamTask> SaveAsync(Caller caller, TeamMember member, AssignedTaskInput i, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        var t = new TeamTask
        {
            Id = Guid.CreateVersion7(),
            HouseId = member.HouseId,
            OwnerId = member.OwnerId,
            Title = i.Title.Trim(),
            Category = i.Category,
            Priority = i.Priority,
            DueDate = i.DueDate,
            Status = MaintenanceStatus.Planned,
            Vendor = string.IsNullOrWhiteSpace(i.Vendor) ? null : i.Vendor.Trim(),
            Recurrence = Recurrence.None,
            Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes,
            CreatedBy = caller.Id,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Tasks.Add(t);
        await db.SaveChangesAsync(ct);
        return t;
    }

    private AssignedTaskDto Dto(TeamTask t, Caller caller) => new(
        t.Id, t.HouseId, t.Title.Text, t.Category, t.Priority, t.DueDate, t.Status, t.Vendor?.Text, t.CompletedOn, t.Recurrence, t.Notes?.Text,
        t.Status is MaintenanceStatus.Planned or MaintenanceStatus.InProgress && t.DueDate < time.Today(), t.CreatedBy == caller.Id);

    private static AssignedNoteDto Dto(TeamTaskNote n, Caller caller, bool byOwner) => new(
        n.Id, n.AuthorId == caller.Id ? NoteAuthor.You : byOwner || n.IsOwnedBy(n.AuthorId) ? NoteAuthor.Owner : NoteAuthor.Someone, n.Text.Text, n.WrittenAt);
}
