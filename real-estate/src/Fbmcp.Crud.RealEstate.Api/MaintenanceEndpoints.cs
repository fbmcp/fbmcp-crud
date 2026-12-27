// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The maintenance of one house. Marking a task done does two things by itself:
/// its actual cost becomes a ledger expense (kept in step with the task), and a recurring task gets its next one.
/// </summary>
internal static class MaintenanceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/maintenance").WithTags("Maintenance");
        g.MapGet("", List).WithName("listMaintenance");
        g.MapPost("", Create).WithName("createMaintenance");
        g.MapPut("/{id:guid}", Update).WithName("updateMaintenance");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteMaintenance");
    }

    /// <summary>A house's tasks: the open ones, the first due first, then the others, the latest first.</summary>
    /// <param name="open">True: only planned and in-progress tasks.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<MaintenanceDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, bool? open, int? page, int? pageSize, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        IQueryable<MaintenanceTask> q = db.Maintenance.AsNoTracking().Where(t => t.HouseId == houseId);
        if (open == true)
        {
            q = q.Where(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress);
        }
        (List<MaintenanceTask> rows, int total) = await q
            .OrderBy(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress ? 0 : 1)
            .ThenBy(t => t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress ? t.DueDate : (DateOnly?)null)
            .ThenByDescending(t => t.DueDate).ThenBy(t => t.Title).ThenBy(t => t.Id).PageAsync(page, pageSize, ct);
        DateOnly today = time.Today();
        return TypedResults.Ok(new PageOf<MaintenanceDto>([.. rows.Select(t => t.Dto(today))], total));
    }

    private static async Task<Results<Created<MaintenanceSaved>, ValidationProblem, NotFound>> Create(
        Guid houseId, MaintenanceInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        DateTimeOffset now = time.GetUtcNow();
        var t = new MaintenanceTask { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        db.Maintenance.Add(t);
        MaintenanceSaved saved = await Save(db, t, body, wasDone: false, now, ct);
        return TypedResults.Created($"/api/v1/houses/{houseId}/maintenance/{t.Id}", saved);
    }

    private static async Task<Results<Ok<MaintenanceSaved>, ValidationProblem, NotFound>> Update(
        Guid houseId, Guid id, MaintenanceInput body, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (!await db.Owns(user, houseId, ct)
            || await db.Maintenance.FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return TypedResults.NotFound();
        }
        bool wasDone = t.Status == MaintenanceStatus.Done;
        return TypedResults.Ok(await Save(db, t, body, wasDone, time.GetUtcNow(), ct));
    }

    /// <summary>Deletes the task and the ledger expense it wrote.</summary>
    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, RealEstateDbContext db, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        int n = await db.Maintenance.Where(t => t.Id == id && t.HouseId == houseId).ExecuteDeleteAsync(ct);
        if (n == 0)
        {
            return TypedResults.NotFound();
        }
        await db.Ledger.Where(e => e.MaintenanceTaskId == id && e.HouseId == houseId).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<MaintenanceSaved> Save(
        RealEstateDbContext db, MaintenanceTask t, MaintenanceInput i, bool wasDone, DateTimeOffset now, CancellationToken ct)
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
            linked.Description = t.Title.Length > 400 ? t.Title[..400] : t.Title;
            linked.UpdatedAt = now;
        }
        else if (linked is not null)
        {
            db.Ledger.Remove(linked);
        }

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

        await db.SaveChangesAsync(ct);
        return new MaintenanceSaved(t.Dto(today), next?.Dto(today));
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
