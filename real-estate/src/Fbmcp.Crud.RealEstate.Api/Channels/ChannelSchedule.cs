// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Wakes the worker of this running copy: something was saved that may have to be sent or read. Another copy need not
/// know, because this one does the work, and the others look by themselves after <see cref="ChannelWorker.LongestSleep"/>.
/// </summary>
internal sealed class ChannelWake : IDisposable
{
    private readonly SemaphoreSlim _news = new(0, 1);

    public void Now()
    {
        try
        {
            _news.Release();
        }
        catch (SemaphoreFullException)
        {
            // It is awake already, or about to be.
        }
    }

    /// <summary>Returns at the first news, also news from before the call, or after <paramref name="longest"/>.</summary>
    public Task WaitAsync(TimeSpan longest, CancellationToken ct) => _news.WaitAsync(longest, ct);

    public void Dispose() => _news.Dispose();
}

/// <summary>
/// Says when there is something to do next, so nothing looks at the database in between. Each condition here is the one
/// by which a loop of the worker decides that something is due, or a wider one: a look too many costs little, and one
/// that is missing would delay the work.
/// </summary>
internal sealed class ChannelSchedule(RealEstateDbContext db, ChannexOptions options, TimeProvider time)
{
    /// <summary>When something is due; in the past: now. Null: nothing is on the platforms.</summary>
    public async Task<DateTimeOffset?> NextAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        // LEAST and GREATEST leave out what is NULL.
        List<DateTimeOffset?> next = await db.Database.SqlQuery<DateTimeOffset?>(
            $"""
             SELECT CASE WHEN EXISTS (SELECT 1 FROM channel_links) THEN LEAST(
                 -- Bookings. After a failure nothing is read before the next try.
                 (SELECT CASE WHEN p.read_retry_at > {now} THEN p.read_retry_at ELSE LEAST(
                      COALESCE(p.read_at + {ChannelReader.CatchUp}, {now}),
                      p.bookings_asked_at,
                      (SELECT min(l.bookings_asked_at) FROM channel_links l),
                      CASE WHEN p.opened_at >= p.read_at THEN p.read_at + {ChannelReader.ForOpenings} END) END
                  FROM channel_progress p),
                 -- Accounts, and nights that open when a new account's bookings have arrived.
                 (SELECT COALESCE(p.accounts_next_at, {now}) FROM channel_progress p),
                 (SELECT min(l.accounts_next_at) FROM channel_links l),
                 (SELECT min(a.imported_at) + {ChannelAccounts.ImportTime} FROM channel_accounts a JOIN channel_links l ON l.house_id = a.house_id
                  WHERE l.nights_held AND a.active),
                 -- Guests' requests, and those whose time to answer is over.
                 (SELECT COALESCE(p.requests_next_at, {now}) FROM channel_progress p),
                 (SELECT min(r.made_at) + {ChannelRequests.AnswerTime} FROM channel_requests r WHERE r.kind <> 'Change'),
                 -- The daily repeat.
                 (SELECT min(COALESCE(l.next_full_at, {now})) FROM channel_links l WHERE l.state = 'Open'),
                 -- Reviews and conversations.
                 (SELECT COALESCE(p.reviews_next_at, {now}) FROM channel_progress p
                  WHERE {options.Reviews} AND EXISTS (SELECT 1 FROM channel_links l WHERE l.reviews_on)),
                 (SELECT LEAST(CASE WHEN {options.Reviews} THEN min(COALESCE(l.reviews_next_at, {now})) END,
                               CASE WHEN {options.Messages} THEN min(COALESCE(l.messages_next_at, {now})) END)
                  FROM channel_links l
                  WHERE l.property_id IS NOT NULL
                    AND EXISTS (SELECT 1 FROM channel_accounts a WHERE a.house_id = l.house_id AND a.active AND a.imported_at IS NOT NULL)),
                 -- Sending. Nights that wait for a reading of the bookings count too: that reading is due soon.
                 (SELECT min(COALESCE(GREATEST(l.retry_at, l.claimed_until), {now})) FROM channel_links l
                  WHERE l.state = 'Open' AND (l.rate_plan_id IS NULL OR l.details_changed)),
                 (SELECT min(COALESCE(GREATEST(c.retry_at, l.claimed_until), {now})) FROM channel_changes c JOIN channel_links l ON l.house_id = c.house_id
                  WHERE l.rate_plan_id IS NOT NULL AND (NOT c.needs_reading OR l.receive_error IS NULL))
             ) END AS "Value"
             """).ToListAsync(ct);
        // These are there also when no house is on the platforms any more.
        List<DateTimeOffset> leftovers = await ChannelLeftovers.Ready(db).OrderBy(l => l.RetryAt != null).ThenBy(l => l.RetryAt).Select(l => l.RetryAt ?? now).Take(1).ToListAsync(ct);
        return leftovers.Count > 0 && (next[0] is not { } at || leftovers[0] < at) ? leftovers[0] : next[0];
    }
}
