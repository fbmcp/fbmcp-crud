// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>Runs <see cref="TeamWork"/> in rounds. Every running copy has one; they share the work through the database.</summary>
internal sealed partial class TeamWorker(IServiceScopeFactory scopes, ILogger<TeamWorker> log) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(3), Evening = TimeSpan.FromMinutes(5), Day = TimeSpan.FromHours(24);

    /// <summary>In the evening everyone's email is due at once.</summary>
    private const int Side = 4;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll([
        .. Enumerable.Range(0, Side).SelectMany(_ => (Task[])[LoopAsync(Tick, (w, ct) => w.PlanAsync(ct), stoppingToken), LoopAsync(Tick, (w, ct) => w.MailAsync(ct), stoppingToken)]),
        LoopAsync(Tick, (w, ct) => w.FollowUpAsync(ct), stoppingToken),
        LoopAsync(Evening, async (w, ct) => { await w.RemindAsync(ct); return false; }, stoppingToken),
        LoopAsync(Day, async (w, ct) => { await w.ClearAsync(ct); return false; }, stoppingToken),
    ]);

    /// <param name="work">Returns whether to go on at once instead of waiting for the next round.</param>
    private async Task LoopAsync(TimeSpan every, Func<TeamWork, CancellationToken, Task<bool>> work, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool more = false;
            try
            {
                await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                more = await work(scope.ServiceProvider.GetRequiredService<TeamWork>(), ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                LogBroken(log, e);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (!more)
            {
                await Task.Delay(every, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    [LoggerMessage(1, LogLevel.Error, "A round of the work for cleaners and coordinators broke off.")]
    private static partial void LogBroken(ILogger log, Exception e);
}
