// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Monitoring.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Monitoring.Api.Bridges;

/// <summary>
/// Executes resilient outbound sync from the transactional outbox, manual sync/reconciliation, and inbound
/// webhook ingestion with loop prevention.
/// </summary>
public sealed class BridgeSyncService(
    MonitoringDbContext db,
    BridgeRegistry registry,
    SecretProtector protector,
    TimeProvider time,
    IConfiguration config)
{
    public const int MaxAttempts = 5;

    public async Task EnqueueAsync(Guid incidentId, Guid bridgeId, OutboxOperation op, string payloadJson, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        db.SyncOutbox.Add(new SyncOutboxItem
        {
            Id = Guid.CreateVersion7(),
            IncidentId = incidentId,
            BridgeId = bridgeId,
            Operation = op,
            PayloadJson = payloadJson,
            Status = OutboxStatus.Pending,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> ProcessPendingOutboxAsync(CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<SyncOutboxItem> batch = await db.SyncOutbox
            .Where(o => o.Status == OutboxStatus.Pending && o.NextAttemptAt <= now)
            .OrderBy(o => o.CreatedAt)
            .Take(20)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        int processed = 0;
        foreach (SyncOutboxItem item in batch)
        {
            await ProcessItemAsync(item, ct).ConfigureAwait(false);
            processed++;
        }
        return processed;
    }

    public async Task<Incident?> SyncIncidentNowAsync(Guid incidentId, CancellationToken ct)
    {
        Incident? incident = await db.Incidents
            .Include(i => i.Evidence)
            .Include(i => i.Timeline)
            .Include(i => i.ExternalLink)
            .FirstOrDefaultAsync(i => i.Id == incidentId, ct)
            .ConfigureAwait(false);
        if (incident is null)
        {
            return null;
        }

        // First flush any pending outbox items for this incident.
        List<SyncOutboxItem> pending = await db.SyncOutbox
            .Where(o => o.IncidentId == incidentId && (o.Status == OutboxStatus.Pending || o.Status == OutboxStatus.Failed))
            .OrderBy(o => o.CreatedAt)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        foreach (SyncOutboxItem item in pending)
        {
            item.Status = OutboxStatus.Pending;
            item.Attempts = 0;
            await ProcessItemAsync(item, ct).ConfigureAwait(false);
        }

        // Reload and pull remote status snapshot if linked and bidirectional.
        incident = await db.Incidents
            .Include(i => i.Evidence)
            .Include(i => i.Timeline)
            .Include(i => i.ExternalLink)
            .ThenInclude(l => l!.Bridge)
            .FirstOrDefaultAsync(i => i.Id == incidentId, ct)
            .ConfigureAwait(false);

        if (incident?.ExternalLink is { } link && link.Bridge.SyncDirection == SyncDirection.Bidirectional)
        {
            IIncidentBridge? adapter = registry.Resolve(link.Provider);
            if (adapter is not null)
            {
                string? secret = protector.Unprotect(link.Bridge.EncryptedSecret);
                try
                {
                    ExternalIssueSnapshot? snap = await adapter.FetchIssueAsync(link, link.Bridge, secret, ct).ConfigureAwait(false);
                    if (snap is not null)
                    {
                        ApplyRemoteStatus(incident, link, snap.ExternalStatusRaw, snap.MappedStatus);
                        link.SyncState = SyncState.Synced;
                        link.LastSyncedAt = time.GetUtcNow();
                        link.LastSyncError = null;
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
                {
                    link.SyncState = SyncState.Failed;
                    link.LastSyncError = ex.Message;
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }
            }
        }
        return incident;
    }

    public async Task<bool> HandleWebhookAsync(Guid bridgeId, IHeaderDictionary headers, string body, CancellationToken ct)
    {
        BridgeConnection? bridge = await db.Bridges.FirstOrDefaultAsync(b => b.Id == bridgeId && b.Enabled, ct).ConfigureAwait(false);
        if (bridge is null)
        {
            return false;
        }
        IIncidentBridge? adapter = registry.Resolve(bridge.Provider);
        if (adapter is null)
        {
            return false;
        }

        string? secret = protector.Unprotect(bridge.EncryptedSecret);
        ExternalWebhookChange? change = adapter.ParseWebhook(headers, body, bridge, secret);
        if (change is null)
        {
            return false;
        }

        ExternalIssueLink? link = await db.ExternalLinks
            .Include(l => l.Incident)
            .ThenInclude(i => i.Timeline)
            .FirstOrDefaultAsync(
                l => l.BridgeId == bridgeId && (l.ExternalId == change.ExternalId || (change.ExternalKey != null && l.ExternalKey == change.ExternalKey)),
                ct)
            .ConfigureAwait(false);
        if (link is null)
        {
            return true;
        }

        DateTimeOffset now = time.GetUtcNow();
        Incident incident = link.Incident;
        ApplyRemoteStatus(incident, link, change.ExternalStatusRaw, change.MappedStatus);

        if (!string.IsNullOrWhiteSpace(change.CommentBody))
        {
            // Loop prevention: skip comments originated by the portal or already ingested by externalCommentId.
            bool isEcho = change.CommentBody.Contains(" via Monitoring Portal]", StringComparison.Ordinal);
            bool exists = !string.IsNullOrEmpty(change.CommentId) &&
                          incident.Timeline.Any(t => t.ExternalCommentId == change.CommentId);
            if (!isEcho && !exists)
            {
                incident.Timeline.Add(new IncidentTimelineEntry
                {
                    Id = Guid.CreateVersion7(),
                    IncidentId = incident.Id,
                    Kind = TimelineEntryKind.Comment,
                    AuthorName = string.IsNullOrWhiteSpace(change.CommentAuthor) ? bridge.Provider.ToString() : change.CommentAuthor,
                    Source = bridge.Provider.ToString().ToLowerInvariant(),
                    Body = change.CommentBody,
                    ExternalCommentId = change.CommentId,
                    CreatedAt = now,
                });
                incident.UpdatedAt = now;
            }
        }

        link.SyncState = SyncState.Synced;
        link.LastSyncedAt = now;
        link.LastSyncError = null;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    private void ApplyRemoteStatus(Incident incident, ExternalIssueLink link, string? externalStatusRaw, IncidentStatus? mappedStatus)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(externalStatusRaw))
        {
            link.ExternalStatusRaw = externalStatusRaw;
        }
        if (mappedStatus is { } next && next != incident.Status)
        {
            IncidentStatus prev = incident.Status;
            incident.Status = next;
            incident.UpdatedAt = now;
            if (next == IncidentStatus.Acknowledged && incident.AcknowledgedAt is null)
            {
                incident.AcknowledgedAt = now;
            }
            if (next is IncidentStatus.Resolved or IncidentStatus.Closed && incident.ResolvedAt is null)
            {
                incident.ResolvedAt = now;
            }
            incident.Timeline.Add(new IncidentTimelineEntry
            {
                Id = Guid.CreateVersion7(),
                IncidentId = incident.Id,
                Kind = TimelineEntryKind.StatusChange,
                AuthorName = link.Provider.ToString(),
                Source = link.Provider.ToString().ToLowerInvariant(),
                Body = $"Status changed from {prev} to {next} ({externalStatusRaw ?? next.ToString()}).",
                CreatedAt = now,
            });
        }
    }

    private async Task ProcessItemAsync(SyncOutboxItem item, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        Incident? incident = await db.Incidents
            .Include(i => i.Evidence)
            .Include(i => i.Timeline)
            .Include(i => i.ExternalLink)
            .FirstOrDefaultAsync(i => i.Id == item.IncidentId, ct)
            .ConfigureAwait(false);
        BridgeConnection? bridge = await db.Bridges.FirstOrDefaultAsync(b => b.Id == item.BridgeId, ct).ConfigureAwait(false);

        if (incident is null || bridge is null || !bridge.Enabled)
        {
            item.Status = OutboxStatus.Completed;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        IIncidentBridge? adapter = registry.Resolve(bridge.Provider);
        if (adapter is null)
        {
            item.Status = OutboxStatus.Failed;
            item.LastError = $"No bridge adapter registered for {bridge.Provider}.";
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        string? secret = protector.Unprotect(bridge.EncryptedSecret);
        string? portalBaseUrl = config["Incidents:PortalBaseUrl"];

        try
        {
            switch (item.Operation)
            {
                case OutboxOperation.Create:
                    {
                        ExternalIssueRef created = await adapter.CreateIssueAsync(incident, bridge, secret, portalBaseUrl, ct).ConfigureAwait(false);
                        if (incident.ExternalLink is null)
                        {
                            db.ExternalLinks.Add(new ExternalIssueLink
                            {
                                Id = Guid.CreateVersion7(),
                                IncidentId = incident.Id,
                                BridgeId = bridge.Id,
                                Provider = bridge.Provider,
                                ExternalId = created.ExternalId,
                                ExternalKey = created.ExternalKey,
                                ExternalUrl = created.ExternalUrl,
                                ExternalStatusRaw = created.ExternalStatusRaw,
                                SyncState = SyncState.Synced,
                                LastSyncedAt = now,
                            });
                        }
                        else
                        {
                            incident.ExternalLink.ExternalId = created.ExternalId;
                            incident.ExternalLink.ExternalKey = created.ExternalKey;
                            incident.ExternalLink.ExternalUrl = created.ExternalUrl;
                            incident.ExternalLink.ExternalStatusRaw = created.ExternalStatusRaw;
                            incident.ExternalLink.SyncState = SyncState.Synced;
                            incident.ExternalLink.LastSyncedAt = now;
                            incident.ExternalLink.LastSyncError = null;
                        }
                        break;
                    }
                case OutboxOperation.Update:
                case OutboxOperation.Transition:
                    {
                        if (incident.ExternalLink is { } link)
                        {
                            await adapter.UpdateIssueAsync(incident, link, bridge, secret, ct).ConfigureAwait(false);
                            link.SyncState = SyncState.Synced;
                            link.LastSyncedAt = now;
                            link.LastSyncError = null;
                        }
                        break;
                    }
                case OutboxOperation.Comment:
                    {
                        if (incident.ExternalLink is { } link &&
                            Guid.TryParse(item.PayloadJson.Trim('"'), out Guid entryId) &&
                            incident.Timeline.FirstOrDefault(t => t.Id == entryId) is { } entry)
                        {
                            await adapter.AddCommentAsync(incident, link, entry, bridge, secret, ct).ConfigureAwait(false);
                            link.SyncState = SyncState.Synced;
                            link.LastSyncedAt = now;
                            link.LastSyncError = null;
                        }
                        break;
                    }
            }

            item.Status = OutboxStatus.Completed;
            item.LastError = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            item.Attempts++;
            item.LastError = ex.Message;
            if (item.Attempts >= MaxAttempts)
            {
                item.Status = OutboxStatus.Failed;
            }
            else
            {
                item.NextAttemptAt = now.AddSeconds(Math.Pow(2, item.Attempts) * 5);
            }
            if (incident.ExternalLink is { } link)
            {
                link.SyncState = item.Status == OutboxStatus.Failed ? SyncState.Failed : SyncState.Pending;
                link.LastSyncError = ex.Message;
                link.RetryCount = item.Attempts;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
