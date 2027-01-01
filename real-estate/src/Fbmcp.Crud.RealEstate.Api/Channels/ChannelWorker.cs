// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using System.Threading.Channels;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Runs it all: one loop reads bookings, one accounts, one guests' requests, one their reviews, one their messages, one
/// queues the daily repeat, and several send. A slow or failing one holds back none of the others. They have a round when
/// something is due, and then every two seconds until nothing is. Otherwise all sleep, until something is saved here,
/// Channex announces something, or the time of the next job has come.
/// </summary>
internal sealed partial class ChannelWorker(
    IServiceScopeFactory scopes, ChannexOptions options, ChannelWake wake, TimeProvider time, ILogger<ChannelWorker> log) : BackgroundService
{
    /// <summary>More than the calls Channex allows can keep busy, so a slow answer holds up nobody.</summary>
    private const int Senders = 8;

    /// <summary>The least time between two rounds.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    /// <summary>One look after this long, whatever is known: another running copy may have stopped in the middle of its work.</summary>
    internal static readonly TimeSpan LongestSleep = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrEmpty(options.WebhookSecret))
        {
            LogNoAnnouncements(log);
        }
        await AskAllAsync(stoppingToken);
        List<ChannelWriter<bool>> rounds = [];
        List<Task> loops = [];
        void Loop<T>(Func<T, CancellationToken, Task<bool>> work)
            where T : notnull
        {
            // A round that is asked for during another one follows it, once.
            Channel<bool> round = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
            rounds.Add(round.Writer);
            loops.Add(LoopAsync(round.Reader, work, stoppingToken));
        }
        Loop<ChannelReader>(async (r, ct) => { await r.RunAsync(ct); return false; });
        Loop<ChannelUpkeep>(async (u, ct) => { await u.AccountsAsync(ct); return false; });
        Loop<ChannelUpkeep>(async (u, ct) => { await u.RequestsAsync(ct); return false; });
        Loop<ChannelUpkeep>(async (u, ct) => { await u.DailyAsync(ct); return false; });
        Loop<ChannelReviews>(async (r, ct) => { await r.RunAsync(ct); return false; });
        Loop<ChannelMessages>((m, ct) => m.RunAsync(ct));
        Loop<ChannelLeftovers>((l, ct) => l.RunAsync(ct));
        for (int i = 0; i < Senders; i++)
        {
            Loop<ChannelSender>((s, ct) => s.SendNextAsync(ct));
        }
        loops.Add(StartRoundsAsync(rounds, stoppingToken));
        await Task.WhenAll(loops);
    }

    /// <summary>Starts a round of all loops whenever something is due.</summary>
    private async Task StartRoundsAsync(List<ChannelWriter<bool>> rounds, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                TimeSpan sleep = await UntilNextAsync(ct);
                if (sleep > TimeSpan.Zero)
                {
                    await wake.WaitAsync(sleep, ct);
                    continue;
                }
                foreach (ChannelWriter<bool> round in rounds)
                {
                    round.TryWrite(true);
                }
                await Task.Delay(Tick, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host stops.
        }
    }

    /// <summary>How long nothing is due. Zero: something is due now.</summary>
    private async Task<TimeSpan> UntilNextAsync(CancellationToken ct)
    {
        try
        {
            await using AsyncServiceScope scope = scopes.CreateWorkerScope();
            DateTimeOffset? next = await scope.ServiceProvider.GetRequiredService<ChannelSchedule>().NextAsync(ct);
            TimeSpan left = next is { } at ? at - time.GetUtcNow() : LongestSleep;
            return left < LongestSleep ? left : LongestSleep;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogBroken(log, e, nameof(ChannelSchedule));
            return Tick;
        }
    }

    /// <summary>Asks for all news once, as soon as the database answers.</summary>
    private async Task AskAllAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                await scope.ServiceProvider.GetRequiredService<RealEstateDbContext>().AskAllAsync(time.GetUtcNow(), ct);
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                LogBroken(log, e, nameof(ChannelWishes));
                await Task.Delay(Tick, time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <param name="work">Returns whether to go on at once instead of waiting for the next round.</param>
    private async Task LoopAsync<T>(ChannelReader<bool> rounds, Func<T, CancellationToken, Task<bool>> work, CancellationToken ct)
        where T : notnull
    {
        try
        {
            await foreach (bool _ in rounds.ReadAllAsync(ct))
            {
                bool more = true;
                while (more)
                {
                    try
                    {
                        await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                        more = await work(scope.ServiceProvider.GetRequiredService<T>(), ct);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        LogBroken(log, e, typeof(T).Name);
                        more = false;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host stops.
        }
    }

    [LoggerMessage(1, LogLevel.Error, "A round of {Part} with Channex broke off.")]
    private static partial void LogBroken(ILogger log, Exception e, string part);

    [LoggerMessage(2, LogLevel.Warning, "Channex:WebhookSecret is not set, so Channex announces nothing: new bookings and guests' requests may arrive up to a day late.")]
    private static partial void LogNoAnnouncements(ILogger log);
}
