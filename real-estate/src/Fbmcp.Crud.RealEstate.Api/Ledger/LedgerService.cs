// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>Money in and out of one house, besides its bookings: rent, mortgage, tax, insurance, bills.</summary>
internal sealed class LedgerService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    public async Task<Outcome<PageOf<LedgerDto>>> ListAsync(
        Caller caller, Guid houseId, DateOnly? from, DateOnly? to, int? page, int? pageSize, CancellationToken ct)
    {
        Checks checks = Paging.Check(page, pageSize);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ReadMoney, ct))
        {
            return Outcome.Missing;
        }
        IQueryable<LedgerEntry> q = db.Ledger.AsNoTracking().Where(e => e.HouseId == houseId);
        if (from is { } f)
        {
            q = q.Where(e => e.Date >= f);
        }
        if (to is { } t)
        {
            q = q.Where(e => e.Date < t);
        }
        (List<LedgerEntry> rows, int total) = await q.OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id)
            .PageAsync(page, pageSize, ct);
        return new PageOf<LedgerDto>([.. rows.Select(e => e.Dto())], total);
    }

    public async Task<Outcome<LedgerDto>> CreateAsync(Caller caller, Guid houseId, LedgerInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeMoney, ct))
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        var e = new LedgerEntry { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(e, body, now);
        db.Ledger.Add(e);
        await db.SaveChangesAsync(ct);
        return e.Dto();
    }

    public async Task<Outcome<LedgerDto>> UpdateAsync(Caller caller, Guid houseId, Guid id, LedgerInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeMoney, ct)
            || await db.Ledger.FirstOrDefaultAsync(e => e.Id == id && e.HouseId == houseId, ct) is not { } e)
        {
            return Outcome.Missing;
        }
        Apply(e, body, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return e.Dto();
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeMoney, ct))
        {
            return Outcome.Missing;
        }
        int n = await db.Ledger.Where(e => e.Id == id && e.HouseId == houseId).ExecuteDeleteAsync(ct);
        return n == 0 ? Outcome.Missing : Outcome.Done;
    }

    private static Checks Check(LedgerInput i) => new Checks()
        .Defined("kind", i.Kind)
        .Defined("category", i.Category)
        .Range("amount", i.Amount, 0m, 100_000_000m)
        .MaxLength("description", i.Description, 400);

    private static void Apply(LedgerEntry e, LedgerInput i, DateTimeOffset now)
    {
        e.Date = i.Date;
        e.Kind = i.Kind;
        e.Category = i.Category;
        e.Amount = i.Amount;
        e.Description = string.IsNullOrWhiteSpace(i.Description) ? null : i.Description.Trim();
        e.UpdatedAt = now;
    }
}
