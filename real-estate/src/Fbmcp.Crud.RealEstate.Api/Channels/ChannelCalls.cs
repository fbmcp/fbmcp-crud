// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Channex counts calls about bookings and guests' requests apart from all others. "Later" ones leave a third free.
/// Reviews count with the others and are "later" too, but what goes wrong with them stops only them.
/// Guests' messages are counted for themselves.
/// </summary>
internal enum CallKind
{
    Bookings,
    BookingsLater,
    Other,
    OtherLater,
    Reviews,

    /// <summary>A reply that its owner just approved. It does not wait behind what runs by itself.</summary>
    Reply,

    /// <summary>A guest's message that waits to be read, or the owner's answer.</summary>
    Messages,

    /// <summary>Looking for messages that nobody announced.</summary>
    MessagesLater,
}

/// <summary>Whose calls stop when a call fails.</summary>
internal enum CallGroup
{
    Bookings,
    Other,
    Reviews,
    Messages,
}

/// <summary>
/// Counts the calls to Channex in the database, for every running copy together. A call too many waits here instead of
/// being refused there.
/// </summary>
internal sealed partial class ChannelCalls(IServiceScopeFactory scopes, ChannexOptions options, TimeProvider time, ILogger<ChannelCalls> log)
{
    /// <summary>So many failures in a row mean that Channex itself is down, and not one house's call.</summary>
    private const int DownAfter = 5;

    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Turn = TimeSpan.FromSeconds(1);

    // A hint only: it saves a write to the database after each call that worked.
    private volatile bool _failing = true;

    /// <summary>Takes a call.</summary>
    /// <exception cref="ChannexException">None is free now.</exception>
    public async Task TakeAsync(CallKind kind, CancellationToken ct)
    {
        if (!await TryAsync(kind, ct))
        {
            throw new ChannexException("Too many calls to Channex at this moment.", notSent: true);
        }
    }

    /// <summary>Takes a call as soon as one is free.</summary>
    /// <exception cref="ChannexException">The calls are stopped, because Channex asked for it or is down.</exception>
    public async Task WaitAsync(CallKind kind, CancellationToken ct)
    {
        while (!await TryAsync(kind, ct))
        {
            if (await PausedAsync(Group(kind), ct))
            {
                throw new ChannexException("The calls to Channex are stopped for a while.", notSent: true);
            }
            await Task.Delay(Turn, ct);
        }
    }

    /// <summary>Whether calls of this kind are stopped, because Channex asked for it or is down.</summary>
    public async Task<bool> PausedAsync(CallGroup group, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        string[] names = group == CallGroup.Reviews ? [Name(CallGroup.Reviews), Name(CallGroup.Other)] : [Name(group)];
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        return await Db(scope).ChannelBudgets.AnyAsync(b => names.Contains(b.Name) && b.PausedUntil > now, ct);
    }

    private async Task<bool> TryAsync(CallKind kind, CancellationToken ct)
    {
        if (kind == CallKind.Reviews && await PausedAsync(CallGroup.Reviews, ct))
        {
            return false;
        }
        CallGroup counted = Group(kind) is CallGroup.Reviews ? CallGroup.Other : Group(kind);
        // Channex allows as many calls about messages as about bookings.
        (double most, double perSecond) = Allowance(options, counted != CallGroup.Other);
        double needed = kind is CallKind.BookingsLater or CallKind.OtherLater or CallKind.Reviews or CallKind.MessagesLater ? 1 + (most / 3) : 1;
        string name = Name(counted);
        DateTimeOffset now = time.GetUtcNow();
        // Its own connection: a caller's open transaction would hold the count, and with it every other call. As the worker,
        // because the count is of all owners together.
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        return await Db(scope).Database.ExecuteSqlAsync(
            $"""
             INSERT INTO channel_budgets AS b (name, free, counted_at, failures) VALUES ({name}, {most - 1}, {now}, 0)
             ON CONFLICT (name) DO UPDATE SET
                 free = LEAST({most}, b.free + {perSecond} * GREATEST(0, EXTRACT(EPOCH FROM {now} - b.counted_at)::float8)) - 1,
                 counted_at = GREATEST({now}, b.counted_at)
             WHERE (b.paused_until IS NULL OR b.paused_until <= {now})
               AND LEAST({most}, b.free + {perSecond} * GREATEST(0, EXTRACT(EPOCH FROM {now} - b.counted_at)::float8)) >= {needed}
             """, ct) > 0;
    }

    /// <summary>
    /// How many calls may go out at once, and how fast new ones become free. Together they stay within Channex's limits
    /// in any minute, hour or day, wherever Channex begins to count.
    /// </summary>
    internal static (double Most, double PerSecond) Allowance(ChannexOptions o, bool bookings)
    {
        (double minute, double longer, double seconds) = bookings ? (o.BookingCallsPerMinute, o.BookingCallsPerHour, 3600d) : (o.CallsPerMinute, o.CallsPerDay, 86_400d);
        double most = Math.Max(1, Math.Min(minute, longer) / 3);
        return (most, Math.Min((minute - most) / 60, (longer - most) / seconds));
    }

    public async Task WorkedAsync(CallGroup group, CancellationToken ct)
    {
        if (!_failing)
        {
            return;
        }
        string name = Name(group);
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        RealEstateDbContext db = Db(scope);
        await db.ChannelBudgets.Where(b => b.Name == name && b.Failures > 0).ExecuteUpdateAsync(u => u.SetProperty(b => b.Failures, 0), ct);
        _failing = await db.ChannelBudgets.AnyAsync(b => b.Failures > 0, ct);
    }

    /// <summary>One house's failure stops nobody else. A limit for all, or many failures in a row, stops every call for a while.</summary>
    public async Task FailedAsync(CallGroup group, ChannexException e)
    {
        bool slow = e.Status == System.Net.HttpStatusCode.TooManyRequests && !e.OneHouse;
        if (!e.Down && !slow)
        {
            return;
        }
        string name = Name(group);
        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
        RealEstateDbContext db = Db(scope);
        if (group == CallGroup.Reviews)
        {
            // Its calls count with the others, so its own row only holds what went wrong.
            DateTimeOffset now = time.GetUtcNow();
            await db.Database.ExecuteSqlAsync($"INSERT INTO channel_budgets (name, free, counted_at, failures) VALUES ({name}, 0, {now}, 0) ON CONFLICT DO NOTHING");
        }
        IQueryable<ChannelBudget> row = db.ChannelBudgets.Where(b => b.Name == name);
        if (!slow)
        {
            _failing = true;
            await row.ExecuteUpdateAsync(u => u.SetProperty(b => b.Failures, b => b.Failures + 1));
            int failures = await row.Select(b => b.Failures).FirstOrDefaultAsync();
            if (failures < DownAfter)
            {
                return;
            }
            TimeSpan pause = FirstPause * Math.Pow(2, Math.Min(failures - DownAfter, 10));
            await PauseAsync(row, pause < LongestPause ? pause : LongestPause, e, name);
            return;
        }
        await PauseAsync(row, e.RetryAfter ?? TimeSpan.FromMinutes(1), e, name);
    }

    private async Task PauseAsync(IQueryable<ChannelBudget> row, TimeSpan wait, ChannexException e, string name)
    {
        DateTimeOffset until = time.GetUtcNow() + (e.RetryAfter > wait ? e.RetryAfter.Value : wait);
        await row.Where(b => b.PausedUntil == null || b.PausedUntil < until).ExecuteUpdateAsync(u => u.SetProperty(b => b.PausedUntil, until));
        LogPaused(log, e, name, until);
    }

    internal static CallGroup Group(CallKind kind) => kind switch
    {
        CallKind.Bookings or CallKind.BookingsLater => CallGroup.Bookings,
        CallKind.Reviews or CallKind.Reply => CallGroup.Reviews,
        CallKind.Messages or CallKind.MessagesLater => CallGroup.Messages,
        _ => CallGroup.Other,
    };

    private static string Name(CallGroup group) => group switch
    {
        CallGroup.Bookings => "bookings",
        CallGroup.Reviews => "reviews",
        CallGroup.Messages => "messages",
        _ => "other",
    };

    private static RealEstateDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();

    [LoggerMessage(1, LogLevel.Warning, "No {Name} call goes to Channex until {Until}.")]
    private static partial void LogPaused(ILogger log, Exception e, string name, DateTimeOffset until);
}
