// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The long lets of one house and their rent. A paid rent is one income entry in the ledger, so it counts once;
/// deleting that entry makes the rent unpaid again.
/// </summary>
internal sealed class TenancyService(RealEstateDbContext db, HouseAccess access, TimeProvider time)
{
    public async Task<Outcome<List<TenancyDto>>> ListAsync(Caller caller, Guid houseId, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ReadStays, ct))
        {
            return Outcome.Missing;
        }
        List<Tenancy> rows = await db.Tenancies.AsNoTracking().Where(t => t.HouseId == houseId)
            .OrderByDescending(t => t.StartsOn).ToListAsync(ct);
        ILookup<Guid, LedgerEntry> paid = await db.PaidRents([houseId], ct);
        return rows.Select(t => Rents.Dto(t, paid[t.Id], time.Today())).ToList();
    }

    public async Task<Outcome<TenancyDto>> CreateAsync(Caller caller, Guid houseId, TenancyInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeStays, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Clash(houseId, null, body.StartsOn, body.EndsOn, ct) is { } clash)
        {
            return Outcome.Refused(clash);
        }
        DateTimeOffset now = time.GetUtcNow();
        var t = new Tenancy { Id = Guid.CreateVersion7(), HouseId = houseId, CreatedAt = now };
        Apply(t, body, now);
        db.Tenancies.Add(t);
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        await db.SaveStayAsync(t, now, ct);
        await tx.CommitAsync(ct);
        return Rents.Dto(t, [], time.Today());
    }

    public async Task<Outcome<TenancyDto>> UpdateAsync(Caller caller, Guid houseId, Guid id, TenancyInput body, CancellationToken ct)
    {
        Checks checks = Check(body);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeStays, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Tenancies.FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return Outcome.Missing;
        }
        if (t.ForgottenAt is not null && (body.TenantName.Trim() != t.Tenant || !string.IsNullOrWhiteSpace(body.Notes) || body.Contact is { Email.Length: > 0 } or { Phone.Length: > 0 }))
        {
            return Outcome.Refused(Forgotten);
        }
        // Nights it already holds stay its own, also when a platform sold them too: its other details can change.
        bool more = body.StartsOn < t.StartsOn || (body.EndsOn ?? DateOnly.MaxValue) > (t.EndsOn ?? DateOnly.MaxValue);
        if (more && await db.Clash(houseId, id, body.StartsOn, body.EndsOn, ct) is { } clash)
        {
            return Outcome.Refused(clash);
        }
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        DateTimeOffset now = time.GetUtcNow();
        Apply(t, body, now);
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        await db.SaveStayAsync(t, now, ct);
        ILookup<Guid, LedgerEntry> paid = await db.PaidRents([houseId], ct);
        await tx.CommitAsync(ct);
        return Rents.Dto(t, paid[t.Id], time.Today());
    }

    public async Task<Outcome<Done>> DeleteAsync(Caller caller, Guid houseId, Guid id, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeStays, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Tenancies.FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return Outcome.Missing;
        }
        await db.LockPeopleOf(houseId, ct);
        db.Tenancies.Remove(t);
        await db.QueueNights(houseId, t.StartsOn, t.EndsOn, ct);
        await db.SaveChangesAsync(ct);
        await db.ForgetAsync([t.PersonId], ct);
        await tx.CommitAsync(ct);
        return Outcome.Done;
    }

    public async Task<Outcome<TenancyDto>> PayRentAsync(Caller caller, Guid houseId, Guid id, RentPaidInput body, CancellationToken ct)
    {
        Checks checks = new Checks().Range("amount", body.Amount, 0m, 10_000_000m);
        if (!checks.Ok)
        {
            return checks;
        }
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeMoney, ct))
        {
            return Outcome.Missing;
        }
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Tenancies.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.HouseId == houseId, ct) is not { } t)
        {
            return Outcome.Missing;
        }
        DateOnly today = time.Today();
        List<LedgerEntry> paid = [.. (await db.PaidRents([houseId], ct))[id]];
        RentDto? rent = Rents.Of(t, paid, today).FirstOrDefault(r => r.DueOn == body.DueOn);
        if (rent is null)
        {
            return checks.Add("dueOn", "No rent of this tenancy is due on this day.");
        }
        if (rent.PaidOn is not null)
        {
            return Outcome.Refused("This rent is already paid.");
        }
        DateTimeOffset now = time.GetUtcNow();
        var entry = new LedgerEntry
        {
            Id = Guid.CreateVersion7(),
            HouseId = houseId,
            Date = body.PaidOn ?? today,
            Kind = LedgerKind.Income,
            Category = LedgerCategory.Rent,
            Amount = body.Amount ?? t.MonthlyRent,
            Description = $"Rent of {t.Tenant}, {body.DueOn.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}",
            TenancyId = id,
            RentMonth = Rents.MonthOf(body.DueOn),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Ledger.Add(entry);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Rents.Dto(t, [.. paid, entry], today);
    }

    private const string Forgotten = "The details of this tenant were deleted, so none can be added. The other details can change.";

    private static Checks Check(TenancyInput i) => new Checks()
        .Required("tenantName", i.TenantName, 200)
        .That(i.StartsOn.Year is >= 1900 and <= 2200, "startsOn", "Not a day a tenancy can start.")
        .That(i.EndsOn is null || i.EndsOn > i.StartsOn, "endsOn", "Must be after the day it starts.")
        .Range("monthlyRent", i.MonthlyRent, 0m, 10_000_000m)
        .Range("deposit", i.Deposit, 0m, 100_000_000m)
        .Range("rentDay", i.RentDay, 1, 31)
        .MaxLength("notes", i.Notes, 4000)
        .Contact(i.Contact);

    private static void Apply(Tenancy t, TenancyInput i, DateTimeOffset now)
    {
        t.TenantName = i.TenantName.Trim();
        t.StartsOn = i.StartsOn;
        t.EndsOn = i.EndsOn;
        t.MonthlyRent = i.MonthlyRent;
        t.Deposit = i.Deposit;
        t.RentDay = i.RentDay;
        t.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes;
        if (i.Contact is { } c)
        {
            t.TenantEmail = PersonMarks.Given(c.Email);
            t.TenantPhone = PersonMarks.Given(c.Phone);
        }
        t.UpdatedAt = now;
    }
}
