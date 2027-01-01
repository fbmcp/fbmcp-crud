// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// What happens by itself for those who help owners: plans the cleanings of houses whose stays changed, reminds on the
/// evening before, sends the emails, and finishes what coordinators marked done. Everything to do is in the database, so
/// nothing is lost and several running copies share it.
/// </summary>
internal sealed partial class TeamWork(RealEstateDbContext db, IPortalMail mail, TimeProvider time, ILogger<TeamWork> log)
{
    /// <summary>Changes that come together go out in one email.</summary>
    public static readonly TimeSpan Gather = TimeSpan.FromMinutes(10);

    /// <summary>The hour at the house at which the cleanings of the next day are told.</summary>
    public const int ReminderHour = 18;

    private static readonly TimeSpan Again = TimeSpan.FromMinutes(5), Crowded = TimeSpan.FromHours(1), Keep = TimeSpan.FromDays(90);

    /// <summary>Plans the cleanings of one house. False: no house waits.</summary>
    public async Task<bool> PlanAsync(CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // The house first: whoever deletes one has it locked while the database removes what belongs to it.
        List<Guid> taken = await db.Database.SqlQuery<Guid>(
            $"""
             SELECT h.id AS "Value" FROM cleaning_wishes w JOIN houses h ON h.id = w.house_id
             ORDER BY w.asked_at, h.id LIMIT 1 FOR KEY SHARE OF h SKIP LOCKED
             """).ToListAsync(ct);
        if (taken is not [Guid id])
        {
            return false;
        }
        CleaningWish? wish = await db.CleaningWishes.FromSql($"SELECT * FROM cleaning_wishes WHERE house_id = {id} FOR UPDATE SKIP LOCKED").AsNoTracking().SingleOrDefaultAsync(ct);
        if (wish is null)
        {
            // Another copy has it. Without an answer here this would try the same house again and again.
            return false;
        }
        House house = await db.Houses.AsNoTracking().SingleAsync(h => h.Id == id, ct);
        List<string> cleaners = await db.Members.Where(m => m.HouseId == id && m.Role == HouseRole.Cleaner).Select(m => m.UserId).ToListAsync(ct);
        if (cleaners.Count == 0)
        {
            await db.Cleanings.Where(c => c.HouseId == id && c.State == CleaningState.Planned).ExecuteDeleteAsync(ct);
        }
        else
        {
            await CompareAsync(house, cleaners, wish.Quiet, ct);
        }
        await db.CleaningWishes.Where(w => w.HouseId == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task CompareAsync(House house, List<string> cleaners, bool quiet, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateOnly today = time.TodayAt(house.TimeZone);
        List<Cleaning> there = await db.Cleanings.Where(c => c.HouseId == house.Id && (c.State == CleaningState.Planned || c.LeavesOn >= today)).ToListAsync(ct);
        List<Guid> known = [.. there.Select(c => c.StayId)];
        List<Staying> stays = [];
        if (!house.Archived)
        {
            stays.AddRange(await db.Bookings.Where(b => b.HouseId == house.Id && b.Status == BookingStatus.Confirmed && (b.CheckOut >= today || known.Contains(b.Id)))
                .Select(b => new Staying(b.Id, b.CheckIn, b.CheckOut)).ToListAsync(ct));
            stays.AddRange(await db.Tenancies.Where(t => t.HouseId == house.Id && (t.EndsOn == null || t.EndsOn >= today || known.Contains(t.Id)))
                .Select(t => new Staying(t.Id, t.StartsOn, t.EndsOn)).ToListAsync(ct));
        }
        List<CleaningChange> changes = CleaningPlan.Compare(house.Id, stays, there, today, now);
        db.Cleanings.AddRange(changes.Select(c => c.Cleaning).Where(c => !known.Contains(c.StayId)));
        foreach (CleaningChange c in quiet ? [] : changes)
        {
            db.Notices.AddRange(cleaners.Select(user => new Notice
            {
                Id = Guid.CreateVersion7(),
                HouseId = house.Id,
                CleaningId = c.Cleaning.Id,
                UserId = user,
                Kind = c.Kind,
                LeavesOn = c.Cleaning.LeavesOn,
                Before = c.Before,
                CreatedAt = now,
                MailAt = mail.Available ? now + Gather : null,
            }));
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Tells those who clean, from the evening before, what the next day has. One step for each time zone that houses are in.</summary>
    public async Task RemindAsync(CancellationToken ct)
    {
        DateOnly from = time.Today(), to = from.AddDays(3);
        List<string?> zones = await db.Cleanings.Where(c => c.State == CleaningState.Planned && c.LeavesOn >= from && c.LeavesOn < to && c.RemindedFor != c.LeavesOn)
            .Join(db.Houses, c => c.HouseId, h => h.Id, (_, h) => h.TimeZone).Distinct().ToListAsync(ct);
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset? due = mail.Available ? now : null;
        foreach (string? zone in zones)
        {
            DateTime there = time.At(zone);
            if (there.Hour < ReminderHour)
            {
                continue;
            }
            DateOnly tomorrow = DateOnly.FromDateTime(there).AddDays(1);
            await db.Database.ExecuteSqlAsync(
                $"""
                 WITH due AS (
                     UPDATE cleanings c SET reminded_for = c.leaves_on FROM houses h
                     WHERE h.id = c.house_id AND c.state = 'Planned' AND c.leaves_on = {tomorrow} AND c.reminded_for IS DISTINCT FROM c.leaves_on
                       AND h.time_zone IS NOT DISTINCT FROM {zone}
                     RETURNING c.id, c.house_id, c.owner_id, c.leaves_on)
                 INSERT INTO notices (id, house_id, owner_id, cleaning_id, user_id, kind, leaves_on, created_at, mail_at)
                 SELECT gen_random_uuid(), d.house_id, d.owner_id, d.id, m.user_id, 'Tomorrow', d.leaves_on, {now}, {due}
                 FROM due d JOIN house_members m ON m.house_id = d.house_id AND m.role = 'Cleaner'
                 ON CONFLICT DO NOTHING
                 """, ct);
        }
    }

    /// <summary>Sends one person everything that is new for them, in one email. False: there is nothing to send.</summary>
    public async Task<bool> MailAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), claim = now + Again;
        // All of the same person, also what is due a little later. A copy that stops in the middle leaves it for the next try.
        List<Notice> taken = await db.Notices.FromSql(
            $"""
             UPDATE notices SET mail_at = {claim} WHERE id IN (
                 SELECT n.id FROM notices n
                 WHERE n.mail_at IS NOT NULL AND n.user_id = (SELECT f.user_id FROM notices f WHERE f.mail_at <= {now} ORDER BY f.mail_at, f.id LIMIT 1)
                 ORDER BY n.id FOR UPDATE SKIP LOCKED)
             RETURNING *
             """).AsNoTracking().ToListAsync(ct);
        if (taken.Count == 0)
        {
            return false;
        }
        List<Guid> ids = [.. taken.Select(n => n.Id)], cleanings = [.. taken.Select(n => n.CleaningId).Distinct()];
        string user = taken[0].UserId;
        // Who cleans there no more hears nothing, and what was seen in the portal is no news.
        List<Guid> houses = await db.Members.Where(m => m.UserId == user && m.Role == HouseRole.Cleaner).Select(m => m.HouseId).ToListAsync(ct);
        Dictionary<Guid, Cleaning> of = await db.Cleanings.AsNoTracking().Where(c => cleanings.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        List<Notice> news = [.. taken.Where(n => houses.Contains(n.HouseId) && (n.SeenAt is null || n.Kind == NoticeKind.Tomorrow))];
        List<Notice> tomorrow = [.. news.Where(n => n.Kind == NoticeKind.Tomorrow && of.TryGetValue(n.CleaningId, out Cleaning? c) && c.State == CleaningState.Planned && c.LeavesOn == n.LeavesOn)];
        int Of(NoticeKind kind) => news.Where(n => n.Kind == kind).Select(n => n.CleaningId).Distinct().Count();
        var told = new CleaningNews(Of(NoticeKind.New), Of(NoticeKind.Moved), Of(NoticeKind.Cancelled), Of(NoticeKind.Urgent), tomorrow.Count, tomorrow.Count(n => of[n.CleaningId].IsUrgent()));
        MailAnswer answer = told == new CleaningNews(0, 0, 0, 0, 0, 0) ? MailAnswer.Taken : await mail.TellAsync(user, told, ct);
        DateTimeOffset? next = answer switch
        {
            MailAnswer.Taken or MailAnswer.Nobody => null,
            MailAnswer.TooMany => now + Crowded,
            _ => claim,
        };
        await db.Notices.Where(n => ids.Contains(n.Id)).ExecuteUpdateAsync(u => u.SetProperty(n => n.MailAt, next), CancellationToken.None);
        return true;
    }

    /// <summary>Makes what follows from a task that a coordinator marked done. False: there is none.</summary>
    public async Task<bool> FollowUpAsync(CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        MaintenanceTask? t = await db.Maintenance.FromSql($"SELECT * FROM maintenance_tasks WHERE follow_up ORDER BY updated_at, id LIMIT 1 FOR UPDATE SKIP LOCKED").SingleOrDefaultAsync(ct);
        if (t is null)
        {
            return false;
        }
        try
        {
            await db.FollowAsync(t, wasDone: false, time.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
        }
        catch (CryptographicException e)
        {
            // Without the owner's key nothing of it can be written. The owner's next save of the task makes up for it.
            LogNoKey(log, e, t.Id);
            db.ChangeTracker.Clear();
            await db.Maintenance.Where(x => x.Id == t.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.FollowUp, false), ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Removes old notices, and invitations that ended.</summary>
    public async Task ClearAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow(), old = now - Keep;
        await db.Notices.Where(n => n.CreatedAt < old && n.MailAt == null).ExecuteDeleteAsync(ct);
        await db.Invitations.Where(i => i.ExpiresAt < now).ExecuteDeleteAsync(ct);
    }

    [LoggerMessage(1, LogLevel.Error, "The key of the owner of task {Id} is missing, so its expense and next task were not made.")]
    private static partial void LogNoKey(ILogger log, Exception e, Guid id);
}
