// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// An owner lets the support look at houses, for a short time, and sees each time they did. The support can change nothing:
/// see <see cref="SupportDesk"/>.
/// </summary>
internal sealed class SupportService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    /// <summary>No vowels, so no words, and nothing that sounds or looks like something else.</summary>
    private const string Letters = "23456789BCDFGHJKMNPQRTVWXZ";

    private const int CodeLength = 12;
    private const int MaxOpen = 5;
    private const int Shown = 20;
    private const int ShownLooks = 200;

    /// <summary>The code as it is compared; null: it is none.</summary>
    public static byte[]? Hash(string? code)
    {
        string plain = (code ?? "").Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        return plain.Length == CodeLength && plain.All(Letters.Contains) ? SHA256.HashData(Encoding.ASCII.GetBytes(plain)) : null;
    }

    /// <summary>The latest visits that were allowed, with each look.</summary>
    public async Task<List<SupportVisitDto>> ListAsync(Caller caller, CancellationToken ct)
    {
        List<SupportVisit> visits = await Mine(caller).AsNoTracking().Include(v => v.Houses).OrderByDescending(v => v.CreatedAt).ThenBy(v => v.Id).Take(Shown).ToListAsync(ct);
        var found = new List<SupportVisitDto>();
        foreach (SupportVisit v in visits)
        {
            found.Add(Dto(v, caller, await db.SupportLooks.AsNoTracking().Where(l => l.VisitId == v.Id).OrderByDescending(l => l.At).Take(ShownLooks).ToListAsync(ct)));
        }
        return found;
    }

    public async Task<Outcome<SupportAllowedDto>> AllowAsync(Caller caller, AllowSupportInput body, CancellationToken ct)
    {
        List<Guid> houses = [.. (body.HouseIds ?? []).Distinct()];
        Checks checks = new Checks().That(houses.Count > 0, "houseIds", "Pick at least one house.").That(body.Hours is 1 or 24 or 72, "hours", "1, 24 or 72 hours.");
        if (!checks.Ok)
        {
            return checks;
        }
        List<string> owners = await access.Houses(caller, HouseAction.AllowSupport).Where(h => houses.Contains(h.Id)).Select(h => h.OwnerId).ToListAsync(ct);
        if (owners.Count != houses.Count)
        {
            return Outcome.Missing;
        }
        if (owners.Exists(o => o != owners[0]))
        {
            return new Checks().Add("houseIds", "These houses have different owners. Allow it for each group of owners on its own.");
        }
        DateTimeOffset now = time.GetUtcNow();
        if (await Mine(caller).CountAsync(v => v.ClosedAt == null && v.EndsAt > now, ct) >= MaxOpen)
        {
            return Outcome.Refused($"Support may look at your houses with {MaxOpen} codes already. End one of them first.");
        }
        string code = RandomNumberGenerator.GetString(Letters, CodeLength);
        var v = new SupportVisit { Id = Guid.CreateVersion7(), OwnerId = owners[0], CodeHash = Hash(code)!, AllowedBy = caller.Id, CreatedAt = now, EndsAt = now.AddHours(body.Hours) };
        v.Houses.AddRange(houses.Select(h => new SupportVisitHouse { HouseId = h }));
        db.SupportVisits.Add(v);
        await db.SaveChangesAsync(ct);
        return new SupportAllowedDto(Dto(v, caller, []), $"{code[..4]}-{code[4..8]}-{code[8..]}");
    }

    /// <summary>Ends a visit. It counts from the support's next request on.</summary>
    public async Task<Outcome<Done>> EndAsync(Caller caller, Guid id, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        return await Mine(caller).Where(v => v.Id == id && v.ClosedAt == null && v.EndsAt > now).ExecuteUpdateAsync(u => u.SetProperty(v => v.ClosedAt, now), ct) == 1
            ? Outcome.Done
            : Outcome.Missing;
    }

    private IQueryable<SupportVisit> Mine(Caller caller) => db.SupportVisits.OwnedBy(caller.Id, db.OwnersWith(caller));

    private static SupportVisitDto Dto(SupportVisit v, Caller caller, List<SupportLook> looks) => new(
        v.Id, v.Ownership(caller), [.. v.Houses.Select(h => h.HouseId).Order()], v.CreatedAt, v.EndsAt, v.ClosedAt, v.StaffId is not null, [.. looks.Select(l => new SupportLookDto(l.HouseId, l.At))]);
}
