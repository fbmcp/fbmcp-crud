// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

/// <summary>
/// Deletes the people out of stays: names, contacts, notes, the platform's number, what they wrote in reviews and messages.
/// The nights, the amounts and the scores stay, because the owner's accounts need them, and say nothing about anyone.
/// </summary>
internal static class GuestErasure
{
    /// <summary>
    /// The caller has opened a transaction and holds the calendar of each house and the people of the owner, so no platform's
    /// news is being saved at the same time. What a platform sends later is stopped by the mark on the stay.
    /// </summary>
    public static async Task EraseStaysAsync(this RealEstateDbContext db, List<Guid> bookings, List<Guid> tenancies, DateTimeOffset now, CancellationToken ct)
    {
        IQueryable<Booking> b = db.Bookings.Where(x => bookings.Contains(x.Id) && x.ForgottenAt == null);
        IQueryable<Tenancy> t = db.Tenancies.Where(x => tenancies.Contains(x.Id) && x.ForgottenAt == null);
        List<Guid> people = await b.Select(x => x.PersonId).Union(t.Select(x => x.PersonId)).ToListAsync(ct);
        List<string> external = await b.Where(x => x.ExternalId != null).Select(x => x.ExternalId!).ToListAsync(ct);

        await db.PersonMarks.Where(m => bookings.Contains(m.BookingId!.Value) || tenancies.Contains(m.TenancyId!.Value)).ExecuteDeleteAsync(ct);
        // Each becomes a stay of nobody in particular, so that it does not lead to the same person's other stays.
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO people (id, owner_id, created_at)
             SELECT s.id, s.owner_id, {now} FROM (
                 SELECT id, owner_id FROM bookings WHERE id = ANY({bookings}) AND forgotten_at IS NULL
                 UNION ALL SELECT id, owner_id FROM tenancies WHERE id = ANY({tenancies}) AND forgotten_at IS NULL) s
             ON CONFLICT (id) DO NOTHING
             """, ct);
        await db.Reviews.Where(r => bookings.Contains(r.BookingId!.Value)).ExecuteUpdateAsync(u => u.SetProperty(r => r.Forgotten, true), ct);
        await db.ChannelRequests.Where(r => external.Contains(r.BookingId!)).ExecuteDeleteAsync(ct);
        // The conversations themselves are kept by another service, which learns it from here.
        await db.MessageThreads.Where(x => external.Contains(x.BookingExternalId!) && !x.Gone).EndAsync(ct);
        // The automatic text names the tenant.
        await db.Ledger.Where(e => tenancies.Contains(e.TenancyId!.Value)).ExecuteUpdateAsync(u => u.SetProperty(e => e.Description, (Sealed?)null), ct);
        // The database takes out the details of every row that gets the mark.
        await b.ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, x => x.Id).SetProperty(x => x.ForgottenAt, now), ct);
        await t.ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, x => x.Id).SetProperty(x => x.ForgottenAt, now), ct);
        await db.ForgetAsync(people, ct);
    }

    /// <summary>Tells fbmcp-messages to delete the conversations. They never come back.</summary>
    public static Task<int> EndAsync(this IQueryable<MessageThread> threads, CancellationToken ct) =>
        threads.ExecuteUpdateAsync(u => u.SetProperty(t => t.Gone, true).SetProperty(t => t.BookingExternalId, (string?)null).SetProperty(t => t.Seen, (string?)null)
            .SetProperty(t => t.Version, t => t.Version + 1).SetProperty(t => t.RetryAt, (DateTimeOffset?)null), ct);
}
