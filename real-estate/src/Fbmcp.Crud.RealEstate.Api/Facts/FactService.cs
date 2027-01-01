// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// What guests and tenants should know about one house: facts, and questions with their answers. The owner writes all
/// of it. Its size is limited for the whole house, so that whoever answers a question can read everything each time.
/// </summary>
internal sealed class FactService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    /// <summary>The most characters all entries of one house may have together.</summary>
    public const int MaxCharacters = 5000;

    public async Task<Outcome<HouseFacts>> ListAsync(Caller caller, Guid houseId, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ReadFacts, ct))
        {
            return Outcome.Missing;
        }
        List<HouseFact> rows = await db.Facts.AsNoTracking().Where(f => f.HouseId == houseId).OrderBy(f => f.CreatedAt).ThenBy(f => f.Id).ToListAsync(ct);
        return new HouseFacts([.. rows.Select(f => f.Dto())], rows.Sum(Size), MaxCharacters);
    }

    public async Task<Outcome<FactDto>> CreateAsync(Caller caller, Guid houseId, FactInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeFacts, ct))
        {
            return Outcome.Missing;
        }
        DateTimeOffset now = time.GetUtcNow();
        var f = new HouseFact { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(f, body, now);
        if (await TooLong(f, ct) is { } problem)
        {
            return Outcome.Refused(problem);
        }
        db.Facts.Add(f);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return f.Dto();
    }

    public async Task<Outcome<FactDto>> UpdateAsync(Caller caller, Guid houseId, Guid id, FactInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeFacts, ct)
            || await db.Facts.FirstOrDefaultAsync(f => f.Id == id && f.HouseId == houseId, ct) is not { } f)
        {
            return Outcome.Missing;
        }
        Apply(f, body, time.GetUtcNow());
        if (await TooLong(f, ct) is { } problem)
        {
            return Outcome.Refused(problem);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return f.Dto();
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct) =>
        await access.MayAsync(caller, houseId, HouseAction.ChangeFacts, ct) && await db.Facts.Where(f => f.Id == id && f.HouseId == houseId).ExecuteDeleteAsync(ct) > 0
            ? Outcome.Done
            : Outcome.Missing;

    /// <summary>What to tell the owner when <paramref name="f"/> does not fit beside the house's other entries; null when it does.
    /// The house is locked, so two saves at once cannot pass the limit together.</summary>
    private async Task<string?> TooLong(HouseFact f, CancellationToken ct)
    {
        List<HouseFact> others = await db.Facts.AsNoTracking().Where(o => o.HouseId == f.HouseId && o.Id != f.Id).ToListAsync(ct);
        int over = others.Sum(Size) + Size(f) - MaxCharacters;
        return over <= 0 ? null : string.Create(CultureInfo.InvariantCulture,
            $"This is {over:N0} {(over == 1 ? "character" : "characters")} too long. All entries of a house together may have {MaxCharacters:N0}.");
    }

    private static int Size(HouseFact f) => f.Text.Text.Length + (f.Question?.Text.Length ?? 0) + (f.Caveat?.Text.Length ?? 0) + (f.Topic?.Text.Length ?? 0);

    private static Checks Check(FactInput i) => new Checks()
        .That(!string.IsNullOrWhiteSpace(i.Text), "text", "Required.")
        .Defined("audience", i.Audience);

    private static void Apply(HouseFact f, FactInput i, DateTimeOffset now)
    {
        f.Text = i.Text.Trim();
        f.Question = Blank(i.Question);
        f.Caveat = Blank(i.Caveat);
        f.Topic = Blank(i.Topic);
        f.Audience = i.Audience;
        f.UpdatedAt = now;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
