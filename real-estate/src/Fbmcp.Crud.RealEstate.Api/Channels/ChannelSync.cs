// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// One round with Channex: first read every booking that is waiting, then send what changed. The order matters: nights
/// that are freed here may already be booked there. When the bookings cannot be read, nothing is sent.
/// </summary>
internal sealed partial class ChannelSync(
    RealEstateDbContext db, ChannelReceiver receiver, ChannelAccounts accounts, ChannelRequests requests, ChannelSender sender, ChannelPause pause, TimeProvider time, ILogger<ChannelSync> log)
{
    /// <summary>The PostgreSQL lock that lets one running copy of the API do this at a time.</summary>
    private const long LockKey = 0x4348_414E_4E45_58;

    /// <summary>Whether something waits to be sent now.</summary>
    public async Task<bool> HasWorkAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        return !pause.Active && await db.Channels.AnyAsync(c =>
            (c.State == ChannelLinkState.Open && (c.RatePlanId == null || c.DetailsChanged) && (c.RetryAt == null || c.RetryAt <= now))
            || (c.RatePlanId != null && db.ChannelChanges.Any(x => x.HouseId == c.HouseId && (x.RetryAt == null || x.RetryAt <= now))), ct);
    }

    /// <param name="ask">Also ask for the linked accounts and the guests' requests, which only Channex knows of.</param>
    public async Task RunAsync(bool ask, CancellationToken ct)
    {
        if (pause.Active || !await db.Channels.AnyAsync(ct))
        {
            return;
        }
        // The lock belongs to the connection, so it stays open for the whole round.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"").SingleAsync(ct))
            {
                return;
            }
            try
            {
                await RoundAsync(ask, ct);
            }
            catch (ChannexException e)
            {
                LogDown(log, e);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({LockKey})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task RoundAsync(bool ask, CancellationToken ct)
    {
        HashSet<Guid> held = await ReadAsync(ct);
        if (ask)
        {
            try
            {
                await accounts.ReadAsync(ct);
                await requests.ReadAsync(ct);
            }
            catch (ChannexException e)
            {
                // Taken nights must still be closed.
                LogNotAsked(log, e);
                db.ChangeTracker.Clear();
            }
        }
        await QueueDailyAsync(ct);
        bool sent = false;
        foreach (ChannelLink link in await db.Channels.AsNoTracking().OrderBy(c => c.CreatedAt).ToListAsync(ct))
        {
            // A house that was taken off opens no night, so an unread booking does not matter there.
            sent |= await sender.SendAsync(link.HouseId, link.State == ChannelLinkState.Open && held.Contains(link.HouseId), ct);
        }
        if (sent)
        {
            // A guest may have booked between the reading and the sending. Its nights are queued again, closed.
            await ReadAsync(ct);
        }
    }

    private async Task<HashSet<Guid>> ReadAsync(CancellationToken ct)
    {
        try
        {
            HashSet<Guid> held = await receiver.DrainAsync(ct);
            pause.Worked();
            return held;
        }
        catch (ChannexException e)
        {
            pause.Failed(e.RetryAfter);
            throw;
        }
    }

    /// <summary>Once a day everything is sent: it adds the new last day and repairs whatever was changed at Channex.</summary>
    private async Task QueueDailyAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        foreach (ChannelLink link in await db.Channels.Include(c => c.House).Where(c => c.State == ChannelLinkState.Open).ToListAsync(ct))
        {
            DateOnly today = ChannelHouse.Today(link.House!, now);
            if (link.FullOn is null || link.FullOn < today)
            {
                link.FullOn = today;
                db.QueueAll(link.HouseId, ChannelChangeKind.Nights);
                db.QueueAll(link.HouseId, ChannelChangeKind.Prices);
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    [LoggerMessage(1, LogLevel.Warning, "The round with Channex stopped. It is tried again.")]
    private static partial void LogDown(ILogger log, Exception e);

    [LoggerMessage(2, LogLevel.Warning, "The linked accounts or the guests' requests could not be read. It is tried again.")]
    private static partial void LogNotAsked(ILogger log, Exception e);
}

/// <summary>Set when Channex says there is something to read.</summary>
internal sealed class ChannelSignal
{
    private int _set;

    public void Wake() => Interlocked.Exchange(ref _set, 1);

    public bool Take() => Interlocked.Exchange(ref _set, 0) == 1;
}

/// <summary>Looks every two seconds whether something changed here or was announced, and asks for bookings once a minute anyway.</summary>
internal sealed partial class ChannelWorker(IServiceScopeFactory scopes, ChannelSignal signal, TimeProvider time, ILogger<ChannelWorker> log)
    : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Poll = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset last = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(Tick, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                ChannelSync sync = scope.ServiceProvider.GetRequiredService<ChannelSync>();
                bool announced = signal.Take();
                bool ask = announced || time.GetUtcNow() - last >= Poll;
                if (ask || await sync.HasWorkAsync(stoppingToken))
                {
                    last = ask ? time.GetUtcNow() : last;
                    await sync.RunAsync(ask, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                LogBroken(log, e);
            }
        }
    }

    [LoggerMessage(1, LogLevel.Error, "A round with Channex broke off.")]
    private static partial void LogBroken(ILogger log, Exception e);
}
