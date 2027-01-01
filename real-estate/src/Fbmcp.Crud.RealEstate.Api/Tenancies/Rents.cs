// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The rents of a tenancy: which are due, and which were paid.</summary>
internal static class Rents
{
    /// <summary>The rent entries of the houses' tenancies, by tenancy.</summary>
    public static async Task<ILookup<Guid, LedgerEntry>> PaidRents(this RealEstateDbContext db, List<Guid> houses, CancellationToken ct) =>
        (await db.Ledger.AsNoTracking().Where(e => houses.Contains(e.HouseId) && e.TenancyId != null).ToListAsync(ct))
        .ToLookup(e => e.TenancyId!.Value);

    /// <summary>
    /// The rents of a tenancy, oldest first, up to the first unpaid one after today. They start with the month the
    /// tenancy was entered here: rent from before that was not asked for here, so it is never called overdue.
    /// </summary>
    public static List<RentDto> Of(Tenancy t, IEnumerable<LedgerEntry> paid, DateOnly today)
    {
        Dictionary<DateOnly, LedgerEntry> byMonth = paid.Where(e => e.RentMonth is not null).ToDictionary(e => e.RentMonth!.Value);
        DateOnly entered = DateOnly.FromDateTime(t.CreatedAt.UtcDateTime);
        List<RentDto> rents = [];
        for (DateOnly month = MonthOf(entered > t.StartsOn ? entered : t.StartsOn); ; month = month.AddMonths(1))
        {
            DateOnly due = month.AddDays(Math.Min(t.RentDay, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
            if (due < t.StartsOn)
            {
                continue;
            }
            if (due >= t.EndsOn)
            {
                return rents;
            }
            LedgerEntry? e = byMonth.GetValueOrDefault(month);
            rents.Add(new RentDto(due, e?.Amount ?? t.MonthlyRent, e?.Date, e is null && due < today));
            if (e is null && due > today)
            {
                return rents;
            }
        }
    }

    public static DateOnly MonthOf(DateOnly d) => new(d.Year, d.Month, 1);

    public static TenancyDto Dto(Tenancy t, IEnumerable<LedgerEntry> paid, DateOnly today) => new(
        t.Id, t.HouseId, t.Tenant, t.StartsOn, t.EndsOn, t.MonthlyRent, t.Deposit, t.RentDay, t.Notes?.Text, t.ForgottenAt is not null,
        Of(t, paid, today), t.CreatedAt, t.UpdatedAt);
}
