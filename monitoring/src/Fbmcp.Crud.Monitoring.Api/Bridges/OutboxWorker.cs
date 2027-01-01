// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.Monitoring.Api.Bridges;

/// <summary>Background worker that drains the incident sync outbox with exponential backoff.</summary>
internal sealed class OutboxWorker(
    IServiceScopeFactory scopes,
    IConfiguration config,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, Exception?> LogOutboxError =
        LoggerMessage.Define(LogLevel.Warning, new EventId(1, nameof(OutboxWorker)), "Incident outbox sync cycle failed.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int seconds = Math.Max(1, config.GetValue("Incidents:OutboxPollSeconds", 5));
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(seconds));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateWorkerScope();
                BridgeSyncService sync = scope.ServiceProvider.GetRequiredService<BridgeSyncService>();
                await sync.ProcessPendingOutboxAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogOutboxError(logger, ex);
            }
        }
    }
}
