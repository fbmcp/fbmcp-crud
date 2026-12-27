// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Runs it all, every two seconds: one loop reads bookings, one accounts, one guests' requests, one their reviews, one queues
/// the daily repeat, and several send. A slow or failing one holds back none of the others.
/// </summary>
internal sealed partial class ChannelWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<ChannelWorker> log) : BackgroundService
{
    /// <summary>More than the calls Channex allows can keep busy, so a slow answer holds up nobody.</summary>
    private const int Senders = 8;

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
    [
        LoopAsync<ChannelReader>(async (r, ct) => { await r.RunAsync(ct); return false; }, stoppingToken),
        LoopAsync<ChannelUpkeep>(async (u, ct) => { await u.AccountsAsync(ct); return false; }, stoppingToken),
        LoopAsync<ChannelUpkeep>(async (u, ct) => { await u.RequestsAsync(ct); return false; }, stoppingToken),
        LoopAsync<ChannelUpkeep>(async (u, ct) => { await u.DailyAsync(ct); return false; }, stoppingToken),
        LoopAsync<ChannelReviews>(async (r, ct) => { await r.RunAsync(ct); return false; }, stoppingToken),
        .. Enumerable.Range(0, Senders).Select(_ => LoopAsync<ChannelSender>((s, ct) => s.SendNextAsync(ct), stoppingToken)),
    ]);

    /// <param name="work">Returns whether to go on at once instead of waiting for the next tick.</param>
    private async Task LoopAsync<T>(Func<T, CancellationToken, Task<bool>> work, CancellationToken ct)
        where T : notnull
    {
        using var timer = new PeriodicTimer(Tick, time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                bool more = true;
                while (more)
                {
                    try
                    {
                        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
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
}
