// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The cleanings at the houses that the caller helps with, and what changed in them.</summary>
internal sealed class AssignedCleaningService(TeamDbContext db, TeamAccess access, TimeProvider time)
{
    private const int MostNotices = 100;

    public async Task<Outcome<List<AssignedCleaningDto>>> ListAsync(Caller caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Checks checks = CleaningService.CheckPeriod(from, to);
        if (!checks.Ok)
        {
            return checks;
        }
        IEnumerable<Guid> may = (await access.HousesAsync(caller, TeamAction.ReadHouse, ct)).Keys;
        Dictionary<Guid, string?> zones = await access.ZonesAsync(may, ct);
        List<TeamCleaning> rows = await db.Cleanings.AsNoTracking().Where(c => may.Contains(c.HouseId) && c.LeavesOn >= from && c.LeavesOn < to)
            .OrderBy(c => c.LeavesOn).ThenBy(c => c.Id).ToListAsync(ct);
        return rows.Select(c => Dto(c, time.TodayAt(zones[c.HouseId]), caller)).ToList();
    }

    public async Task<Outcome<AssignedCleaningDto>> SetDoneAsync(Caller caller, Guid id, DoneInput body, CancellationToken ct)
    {
        TeamCleaning? c = await db.Cleanings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || await access.FindAsync(caller, c.HouseId, TeamAction.ChangeCleanings, ct) is null)
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        (CleaningState state, DateTimeOffset? at, string? by) = body.Done ? (CleaningState.Done, now, caller.Id) : (CleaningState.Planned, (DateTimeOffset?)null, (string?)null);
        // In one step: the plan may cancel it at this moment.
        if (await db.Cleanings.Where(x => x.Id == id && x.State != CleaningState.Cancelled)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.State, state).SetProperty(x => x.DoneAt, at).SetProperty(x => x.DoneBy, by).SetProperty(x => x.UpdatedAt, now), ct) != 1)
        {
            return Outcome.Refused("This cleaning was cancelled.");
        }
        (c.State, c.DoneAt, c.DoneBy) = (state, at, by);
        return Dto(c, time.TodayAt(await access.ZoneAsync(c.HouseId, ct)), caller);
    }

    /// <summary>The latest changes, the newest first.</summary>
    public async Task<List<NoticeDto>> NoticesAsync(Caller caller, CancellationToken ct)
    {
        IEnumerable<Guid> may = (await access.HousesAsync(caller, TeamAction.ReadHouse, ct)).Keys;
        return await db.Notices.Where(n => n.UserId == caller.Id && may.Contains(n.HouseId)).OrderByDescending(n => n.CreatedAt).ThenBy(n => n.Id).Take(MostNotices)
            .Select(n => new NoticeDto(n.Id, n.HouseId, n.Kind, n.LeavesOn, n.Before, n.CreatedAt, n.SeenAt != null)).ToListAsync(ct);
    }

    public async Task<Outcome<Done>> SeenAsync(Caller caller, SeenInput body, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), upTo = body.UpTo.ToUniversalTime();
        await db.Notices.Where(n => n.UserId == caller.Id && n.SeenAt == null && n.CreatedAt <= upTo).ExecuteUpdateAsync(u => u.SetProperty(n => n.SeenAt, now), ct);
        return Outcome.Done;
    }

    private static AssignedCleaningDto Dto(TeamCleaning c, DateOnly today, Caller caller) => new(
        c.Id, c.HouseId, c.ArrivesOn, c.LeavesOn, c.NextArrival, c.State, c.NextArrival == c.LeavesOn, c.State == CleaningState.Planned && c.LeavesOn < today, c.DoneAt,
        c.DoneBy == caller.Id);
}
