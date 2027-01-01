// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

/// <summary>How long details of people are kept. The installation sets it; the same counts for everyone.</summary>
/// <param name="Guests">Days after a guest left.</param>
/// <param name="Tenants">Days after a tenant moved out. Longer, because of claims and taxes about a long let.</param>
/// <param name="CodeViews">Days that it stays known who looked at a code of a house.</param>
/// <param name="SupportVisits">Days that it stays known when the support looked at a house.</param>
public sealed record KeepingOptions(int Guests, int Tenants, int CodeViews, int SupportVisits)
{
    public static KeepingOptions Read(IConfiguration config) =>
        new(config.KeepingDays("Guests", 1095), config.KeepingDays("Tenants", 2555), config.KeepingDays("CodeViews", 365), config.KeepingDays("SupportVisits", 365));
}

/// <summary>Deletes the details of people whose time is over, every day.</summary>
internal sealed class KeepingWork(RealEstateDbContext db, KeepingOptions keep, TimeProvider time) : IDeletesOld
{
    private const int Batch = 500;

    /// <summary>Long after the key of an owner who ended was destroyed.</summary>
    private const int EndedDays = 30;

    public async Task RunAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), views = now.AddDays(-keep.CodeViews);
        DateOnly guests = time.Today().AddDays(-keep.Guests), tenants = time.Today().AddDays(-keep.Tenants);
        IQueryable<Booking> stays = db.Bookings.Where(b => b.ForgottenAt == null && b.CheckOut < guests);
        IQueryable<Tenancy> lets = db.Tenancies.Where(t => t.ForgottenAt == null && t.EndsOn < tenants);
        while (await stays.Select(b => b.HouseId).Union(lets.Select(t => t.HouseId)).Take(Batch).ToListAsync(ct) is { Count: > 0 } houses)
        {
            foreach (Guid house in houses)
            {
                await using IDbContextTransaction tx = await db.LockCalendar(house, ct);
                if (await db.Houses.Where(h => h.Id == house).Select(h => h.OwnerId).FirstOrDefaultAsync(ct) is { } owner)
                {
                    await db.LockPeople(owner, ct);
                    await db.EraseStaysAsync(
                        await stays.Where(b => b.HouseId == house).OrderBy(b => b.CheckOut).Select(b => b.Id).Take(Batch).ToListAsync(ct),
                        await lets.Where(t => t.HouseId == house).OrderBy(t => t.EndsOn).Select(t => t.Id).Take(Batch).ToListAsync(ct), now, ct);
                }
                await tx.CommitAsync(ct);
            }
        }
        // A conversation whose booking was only learnt after its guest was deleted.
        await db.MessageThreads.Where(t => !t.Gone && db.Bookings.Any(b => b.ExternalId == t.BookingExternalId && b.ForgottenAt != null)).EndAsync(ct);
        await db.CodeViews.Where(v => v.At < views).ExecuteDeleteAsync(ct);
        DateTimeOffset visits = now.AddDays(-keep.SupportVisits), ended = now.AddDays(-EndedDays);
        await db.SupportVisits.Where(v => v.EndsAt < visits).ExecuteDeleteAsync(ct);
        await db.EndedOwners.Where(e => e.At < ended).ExecuteDeleteAsync(ct);
    }
}
