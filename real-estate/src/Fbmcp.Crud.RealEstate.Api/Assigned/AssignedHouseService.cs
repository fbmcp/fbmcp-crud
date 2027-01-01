// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>What coordinators and cleaners see of the houses they help with, who stays there, and the codes.</summary>
internal sealed class AssignedHouseService(TeamDbContext db, TeamAccess access)
{
    public async Task<List<AssignedHouseDto>> ListAsync(Caller caller, CancellationToken ct) =>
        [.. (await access.PlacesAsync(caller, ct)).Select(x => new AssignedHouseDto(
            x.House.Id, x.House.Name, x.House.Address, x.House.Postcode, x.House.Neighbourhood, x.House.City, x.House.Country, x.Member.Role,
            TeamAccess.May(x.Member.Role, x.Member.SeesContacts, x.Member.SeesCodes, TeamAction.ReadContacts), x.Member.SeesCodes))];

    /// <summary>Who stays in a period, at the houses that the caller coordinates.</summary>
    public async Task<Outcome<List<AssignedStayDto>>> StaysAsync(Caller caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        Checks checks = CleaningService.CheckPeriod(from, to);
        if (!checks.Ok)
        {
            return checks;
        }
        IEnumerable<Guid> houses = (await access.HousesAsync(caller, TeamAction.ReadStays, ct)).Keys;
        List<TeamBooking> bookings = await db.Bookings.AsNoTracking()
            .Where(b => houses.Contains(b.HouseId) && b.Status != BookingStatus.Cancelled && b.CheckIn < to && b.CheckOut >= from).ToListAsync(ct);
        List<TeamTenancy> tenancies = await db.Tenancies.AsNoTracking()
            .Where(t => houses.Contains(t.HouseId) && t.StartsOn < to && (t.EndsOn == null || t.EndsOn >= from)).ToListAsync(ct);
        return bookings.Select(b => new AssignedStayDto(b.Id, b.HouseId, StayKind.Booking, b.GuestName?.Text, b.Guests, b.CheckIn, b.CheckOut, b.Status == BookingStatus.Confirmed))
            .Concat(tenancies.Select(t => new AssignedStayDto(t.Id, t.HouseId, StayKind.Tenancy, t.TenantName?.Text ?? "Tenant", null, t.StartsOn, t.EndsOn, true)))
            .OrderBy(s => s.From).ThenBy(s => s.Id).ToList();
    }

    /// <summary>How to reach whoever stays.</summary>
    public async Task<Outcome<AssignedContactDto>> ContactAsync(Caller caller, Guid stayId, CancellationToken ct)
    {
        Guid? house = await db.Bookings.Where(b => b.Id == stayId).Select(b => (Guid?)b.HouseId).FirstOrDefaultAsync(ct)
            ?? await db.Tenancies.Where(t => t.Id == stayId).Select(t => (Guid?)t.HouseId).FirstOrDefaultAsync(ct);
        if (house is not { } id || await access.FindAsync(caller, id, TeamAction.ReadContacts, ct) is null)
        {
            return Outcome.Missing;
        }
        // The columns are closed to this account. The function checks the right once more.
        List<Contact> found = await db.Database.SqlQuery<Contact>($"SELECT place, owner_id, phone, email FROM team_contact({stayId})").ToListAsync(ct);
        return found is not [Contact c]
            ? Outcome.Missing
            : new AssignedContactDto(
                c.Phone is null ? null : await db.OpenAsync(c.OwnerId, c.Place + "_phone", stayId, c.Phone, ct),
                c.Email is null ? null : await db.OpenAsync(c.OwnerId, c.Place + "_email", stayId, c.Email, ct));
    }

    public async Task<List<AssignedCodeDto>> CodesAsync(Caller caller, CancellationToken ct)
    {
        IEnumerable<Guid> houses = (await access.HousesAsync(caller, TeamAction.ReadCodes, ct)).Keys;
        return [.. (await db.Codes.AsNoTracking().Where(c => houses.Contains(c.HouseId)).OrderBy(c => c.Id).ToListAsync(ct))
            .Select(c => new AssignedCodeDto(c.Id, c.HouseId, c.Label.Text))];
    }

    /// <summary>Gives out one code. The database notes who got it.</summary>
    public async Task<Outcome<CodeTextDto>> ViewCodeAsync(Caller caller, Guid id, CancellationToken ct)
    {
        Guid? house = await db.Codes.Where(c => c.Id == id).Select(c => (Guid?)c.HouseId).FirstOrDefaultAsync(ct);
        if (house is not { } h || await access.FindAsync(caller, h, TeamAction.ReadCodes, ct) is null)
        {
            return Outcome.Missing;
        }
        List<Code> found = await db.Database.SqlQuery<Code>($"SELECT owner_id, code AS text FROM team_code({id})").ToListAsync(ct);
        return found is not [Code c] ? Outcome.Missing : new CodeTextDto(await db.OpenAsync(c.OwnerId, "house_codes.code", id, c.Text, ct));
    }

    private sealed record Contact(string Place, string OwnerId, string? Phone, string? Email);

    private sealed record Code(string OwnerId, string Text);
}
