// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

public sealed record CodeInput(string Label, string Code);

public sealed record CodeDto(Guid Id, Guid HouseId, string Label, string Code, DateTimeOffset UpdatedAt);

/// <summary>The codes of a house's doors, gates and lockers, for its owner.</summary>
internal sealed class CodeService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    public const int MaxPerHouse = 50;

    public async Task<Outcome<List<CodeDto>>> ListAsync(Caller caller, Guid houseId, CancellationToken ct) =>
        await access.MayAsync(caller, houseId, HouseAction.ReadCodes, ct)
            ? (await db.Codes.AsNoTracking().Where(c => c.HouseId == houseId).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct)).Select(Dto).ToList()
            : Outcome.Missing;

    public async Task<Outcome<CodeDto>> CreateAsync(Caller caller, Guid houseId, CodeInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeCodes, ct))
        {
            return Outcome.Missing;
        }
        if (await db.Codes.CountAsync(c => c.HouseId == houseId, ct) >= MaxPerHouse)
        {
            return Outcome.Refused($"A house can have {MaxPerHouse} codes.");
        }
        DateTimeOffset now = time.GetUtcNow();
        var c = new HouseCode { Id = Guid.CreateVersion7(), HouseId = houseId, Label = body.Label.Trim(), Code = body.Code.Trim(), CreatedAt = now, UpdatedAt = now };
        db.Codes.Add(c);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Dto(c);
    }

    public async Task<Outcome<CodeDto>> UpdateAsync(Caller caller, Guid houseId, Guid id, CodeInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeCodes, ct) || await db.Codes.FirstOrDefaultAsync(c => c.Id == id && c.HouseId == houseId, ct) is not { } c)
        {
            return Outcome.Missing;
        }
        (c.Label, c.Code, c.UpdatedAt) = (body.Label.Trim(), body.Code.Trim(), time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Dto(c);
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct) =>
        await access.MayAsync(caller, houseId, HouseAction.ChangeCodes, ct) && await db.Codes.Where(c => c.Id == id && c.HouseId == houseId).ExecuteDeleteAsync(ct) > 0
            ? Outcome.Done
            : Outcome.Missing;

    private static Checks Check(CodeInput i) => new Checks().Required("label", i.Label, 100).Required("code", i.Code, 200);

    private static CodeDto Dto(HouseCode c) => new(c.Id, c.HouseId, c.Label.Text, c.Code.Text, c.UpdatedAt);
}
