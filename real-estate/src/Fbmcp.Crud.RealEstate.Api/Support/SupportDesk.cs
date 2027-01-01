// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// What someone of the support sees at the houses of an owner who allowed it. It works with the database account of people who
/// help an owner. That account reads the houses of a visit only through functions, which check the visit and note each look
/// by themselves. So no mistake here can show more, or change anything.
/// </summary>
internal sealed partial class SupportDesk(TeamDbContext db, ILogger<SupportDesk> log)
{
    /// <summary>Uses the code that an owner told. 404: there is none, it was used by someone else, its time is over, or the houses are one's own.</summary>
    public async Task<Outcome<OpenVisitDto>> OpenAsync(Caller caller, SupportCodeInput body, CancellationToken ct)
    {
        if (SupportService.Hash(body.Code) is not { } hash
            || await db.Database.SqlQuery<Guid?>($"SELECT support_open({hash}) AS \"Value\"").SingleAsync(ct) is not { } visit)
        {
            LogRefused(log, caller.Id);
            return Outcome.Missing;
        }
        LogOpened(log, visit, caller.Id);
        return (await ListAsync(ct)).Find(v => v.Id == visit) is { } open ? open : Outcome.Missing;
    }

    /// <summary>The visits that the signed-in one may make now. The database knows who asks.</summary>
    public async Task<List<OpenVisitDto>> ListAsync(CancellationToken ct) =>
        [.. (await db.Database.SqlQuery<Place>($"SELECT visit_id, ends_at, house_id, name FROM support_visits_open()").ToListAsync(ct))
            .GroupBy(p => (p.VisitId, p.EndsAt)).Select(g => new OpenVisitDto(g.Key.VisitId, g.Key.EndsAt, [.. g.Select(p => new OpenVisitHouseDto(p.HouseId, p.Name))]))];

    /// <summary>One house. Its owner sees that it was looked at.</summary>
    public async Task<Outcome<SupportHouseDto>> HouseAsync(Caller caller, Guid visit, Guid house, CancellationToken ct)
    {
        string? found = await db.Database.SqlQuery<string?>($"SELECT support_house({visit}, {house})::text AS \"Value\"").SingleAsync(ct);
        if (found is null)
        {
            return Outcome.Missing;
        }
        LogLooked(log, visit, house, caller.Id);
        return JsonSerializer.Deserialize<SupportHouseDto>(found, CrudHost.Json)!;
    }

    private sealed record Place(Guid VisitId, DateTimeOffset EndsAt, Guid HouseId, string Name);

    [LoggerMessage(1, LogLevel.Information, "Support visit {Visit} was opened by {Staff}.")]
    private static partial void LogOpened(ILogger log, Guid visit, string staff);

    [LoggerMessage(2, LogLevel.Information, "House {House} was looked at in support visit {Visit} by {Staff}.")]
    private static partial void LogLooked(ILogger log, Guid visit, Guid house, string staff);

    [LoggerMessage(3, LogLevel.Warning, "{Staff} tried a support code that opens nothing.")]
    private static partial void LogRefused(ILogger log, string staff);
}
