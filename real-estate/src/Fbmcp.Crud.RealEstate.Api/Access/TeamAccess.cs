// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.ComponentModel;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>What someone can want to do at a house that belongs to someone else.</summary>
internal enum TeamAction
{
    /// <summary>Its name and address, and when guests come and go.</summary>
    ReadHouse,

    /// <summary>Mark a cleaning done, or not done after all.</summary>
    ChangeCleanings,
    ReportProblem,

    /// <summary>The bookings and tenancies, with the names of the guests.</summary>
    ReadStays,
    ReadContacts,
    ReadTasks,

    /// <summary>Add a task, mark one done, and write a remark. Never a cost.</summary>
    WorkOnTasks,
    ReadCodes,
}

/// <summary>
/// Who may do what at a house of someone else. Every use case of coordinators and cleaners asks here. The roles are read
/// from the database at each request, so what an owner takes away is gone at once. The database keeps to the same
/// roles by itself, with an account of its own. That an archived house is closed, only this knows.
/// </summary>
internal sealed class TeamAccess(TeamDbContext db, OwnerKeys keys)
{
    public static bool May(HouseRole role, bool seesContacts, bool seesCodes, TeamAction action) => action switch
    {
        TeamAction.ReadHouse or TeamAction.ChangeCleanings or TeamAction.ReportProblem => true,
        TeamAction.ReadStays or TeamAction.ReadTasks or TeamAction.WorkOnTasks => role == HouseRole.Coordinator,
        TeamAction.ReadContacts => role == HouseRole.Coordinator && seesContacts,
        TeamAction.ReadCodes => seesCodes,
        _ => throw new InvalidEnumArgumentException(nameof(action), (int)action, typeof(TeamAction)),
    };

    /// <summary>The houses at which <paramref name="caller"/> may do <paramref name="action"/>, each with what they may do there.</summary>
    public async Task<IReadOnlyDictionary<Guid, TeamMember>> HousesAsync(Caller caller, TeamAction action, CancellationToken ct)
    {
        List<TeamMember> all = await Mine(caller).ToListAsync(ct);
        var may = all.Where(m => May(m.Role, m.SeesContacts, m.SeesCodes, action)).ToDictionary(m => m.HouseId);
        foreach (string owner in may.Values.Select(m => m.OwnerId).Distinct(StringComparer.Ordinal))
        {
            // What the owners wrote is opened in code that cannot wait.
            await keys.PrepareAsync(owner, ct);
        }
        return may;
    }

    /// <summary>The houses that <paramref name="caller"/> helps with, by name, each with what they may do there.</summary>
    public async Task<List<(TeamHouse House, TeamMember Member)>> PlacesAsync(Caller caller, CancellationToken ct)
    {
        IReadOnlyDictionary<Guid, TeamMember> may = await HousesAsync(caller, TeamAction.ReadHouse, ct);
        return [.. (await db.Houses.AsNoTracking().Where(h => may.Keys.Contains(h.Id)).OrderBy(h => h.Name).ThenBy(h => h.Id).ToListAsync(ct)).Select(h => (h, may[h.Id]))];
    }

    /// <summary>The time zones of houses that the caller may read.</summary>
    public Task<Dictionary<Guid, string?>> ZonesAsync(IEnumerable<Guid> houses, CancellationToken ct) =>
        db.Houses.Where(h => houses.Contains(h.Id)).ToDictionaryAsync(h => h.Id, h => h.TimeZone, ct);

    public Task<string?> ZoneAsync(Guid house, CancellationToken ct) => db.Houses.Where(h => h.Id == house).Select(h => h.TimeZone).FirstOrDefaultAsync(ct);

    /// <summary>What <paramref name="caller"/> may do at the house <paramref name="id"/>; null: not this, or nothing.</summary>
    public async Task<TeamMember?> FindAsync(Caller caller, Guid id, TeamAction action, CancellationToken ct)
    {
        TeamMember? m = await Mine(caller).FirstOrDefaultAsync(x => x.HouseId == id, ct);
        if (m is null || !May(m.Role, m.SeesContacts, m.SeesCodes, action))
        {
            return null;
        }
        await keys.PrepareAsync(m.OwnerId, ct);
        return m;
    }

    private IQueryable<TeamMember> Mine(Caller caller) =>
        db.Members.AsNoTracking().Where(m => m.UserId == caller.Id && db.Houses.Any(h => h.Id == m.HouseId && !h.Archived));
}
