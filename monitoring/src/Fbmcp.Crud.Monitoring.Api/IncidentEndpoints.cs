// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Auth;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Monitoring.Api.Bridges;
using Fbmcp.Crud.Monitoring.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Monitoring.Api;

internal static class IncidentEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/incidents").WithTags("Incidents");

        g.MapGet("/config", GetConfig).WithName("getIncidentConfig").WithTags("Config");
        g.MapPut("/config", UpdateConfig).WithName("updateIncidentConfig").WithTags("Config");

        g.MapGet("/summary", GetSummary).WithName("getIncidentSummary");
        g.MapGet("", List).WithName("listIncidents");
        g.MapPost("", Create).WithName("createIncident");
        g.MapGet("/{id:guid}", Get).WithName("getIncident");
        g.MapPatch("/{id:guid}", Update).WithName("updateIncident");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteIncident");

        g.MapPost("/{id:guid}/comments", AddComment).WithName("addIncidentComment");
        g.MapPost("/{id:guid}/evidence", AddEvidence).WithName("addIncidentEvidence");
        g.MapDelete("/{id:guid}/evidence/{evidenceId:guid}", DeleteEvidence).WithName("deleteIncidentEvidence");
        g.MapPost("/{id:guid}/sync", SyncNow).WithName("syncIncident");
    }

    /// <summary>Where fbmcp-c opens and resolves the incidents of its alerts.</summary>
    public const string Alerts = "/internal/v1/incidents";

    /// <summary>Who those incidents are from.</summary>
    private static readonly ClaimsPrincipal AlertRules = new(new ClaimsIdentity(
        [new Claim(AuthClaims.Subject, "alert-rules"), new Claim(AuthClaims.UserName, "Alert rules")], "service"));

    /// <summary>The same calls for fbmcp-c itself. No user is behind them.</summary>
    public static void MapAlerts(WebApplication app)
    {
        RouteGroupBuilder g = app.MapGroup(Alerts).AllowAnonymous().WorksAcrossUsers().ExcludeFromDescription();
        g.MapPost("", (IncidentCreateInput body, MonitoringDbContext db, BridgeSyncService sync, TimeProvider time, CancellationToken ct) => Create(body, AlertRules, db, sync, time, ct));
        g.MapGet("/{id:guid}", Get);
        g.MapPatch("/{id:guid}", (Guid id, IncidentUpdateInput body, MonitoringDbContext db, BridgeSyncService sync, TimeProvider time, CancellationToken ct) => Update(id, body, AlertRules, db, sync, time, ct));
        g.MapPost("/{id:guid}/comments", (Guid id, IncidentCommentInput body, MonitoringDbContext db, BridgeSyncService sync, TimeProvider time, CancellationToken ct) => AddComment(id, body, AlertRules, db, sync, time, ct));
    }

    private static async Task<IncidentSetting?> ResolveSettingAsync(MonitoringDbContext db, string? workspace, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            IncidentSetting? scoped = await db.IncidentSettings
                .AsNoTracking()
                .Include(s => s.DefaultBridge)
                .FirstOrDefaultAsync(s => s.WorkspaceSlug == workspace, ct)
                .ConfigureAwait(false);
            if (scoped is not null)
            {
                return scoped;
            }
        }
        return await db.IncidentSettings
            .AsNoTracking()
            .Include(s => s.DefaultBridge)
            .FirstOrDefaultAsync(s => s.WorkspaceSlug == string.Empty, ct)
            .ConfigureAwait(false);
    }

    private static async Task<Ok<IncidentConfigDto>> GetConfig(string? workspace, MonitoringDbContext db, CancellationToken ct)
    {
        IncidentSetting? s = await ResolveSettingAsync(db, workspace, ct).ConfigureAwait(false);
        if (s is null)
        {
            return TypedResults.Ok(new IncidentConfigDto(false, IncidentMode.Disabled, workspace, null, null, null));
        }
        return TypedResults.Ok(new IncidentConfigDto(
            s.Enabled,
            s.Enabled ? s.Mode : IncidentMode.Disabled,
            string.IsNullOrEmpty(s.WorkspaceSlug) ? null : s.WorkspaceSlug,
            s.DefaultBridgeId?.ToString("D"),
            s.DefaultBridge?.Name,
            s.DefaultBridge?.Provider));
    }

    private static async Task<Results<Ok<IncidentConfigDto>, ValidationProblem>> UpdateConfig(
        IncidentConfigInput body,
        ClaimsPrincipal principal,
        MonitoringDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        Checks checks = new Checks().Defined("mode", body.Mode);
        Guid? bridgeId = null;
        if (!string.IsNullOrWhiteSpace(body.DefaultBridgeId))
        {
            if (Guid.TryParse(body.DefaultBridgeId, out Guid parsed))
            {
                bridgeId = parsed;
            }
            else
            {
                checks.Add("defaultBridgeId", "Must be a valid bridge UUID.");
            }
        }
        if (!checks.Ok)
        {
            return checks.Problem();
        }

        string slug = (body.WorkspaceSlug ?? string.Empty).Trim();
        IncidentSetting? s = await db.IncidentSettings.FirstOrDefaultAsync(x => x.WorkspaceSlug == slug, ct).ConfigureAwait(false);
        if (s is null)
        {
            s = new IncidentSetting { Id = Guid.CreateVersion7(), WorkspaceSlug = slug };
            db.IncidentSettings.Add(s);
        }

        s.Enabled = body.Enabled;
        s.Mode = body.Enabled ? body.Mode : IncidentMode.Disabled;
        s.DefaultBridgeId = body.Enabled && body.Mode == IncidentMode.Bridged ? bridgeId : null;
        s.UpdatedAt = time.GetUtcNow();
        s.UpdatedBy = principal.User().UserName;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        BridgeConnection? bridge = s.DefaultBridgeId is { } bid
            ? await db.Bridges.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bid, ct).ConfigureAwait(false)
            : null;
        return TypedResults.Ok(new IncidentConfigDto(
            s.Enabled,
            s.Mode,
            string.IsNullOrEmpty(s.WorkspaceSlug) ? null : s.WorkspaceSlug,
            s.DefaultBridgeId?.ToString("D"),
            bridge?.Name,
            bridge?.Provider));
    }

    private static async Task<Ok<IncidentSummaryDto>> GetSummary(string? workspace, MonitoringDbContext db, CancellationToken ct)
    {
        IQueryable<Incident> q = db.Incidents.AsNoTracking().Include(i => i.ExternalLink);
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            q = q.Where(i => i.WorkspaceSlug == workspace);
        }
        List<Incident> all = await q.ToListAsync(ct).ConfigureAwait(false);
        List<Incident> open = all.Where(i => i.Status is not (IncidentStatus.Resolved or IncidentStatus.Closed)).ToList();

        double? mtta = AverageMinutes(all.Where(i => i.AcknowledgedAt is not null), i => (i.AcknowledgedAt!.Value - i.CreatedAt).TotalMinutes);
        double? mttr = AverageMinutes(all.Where(i => i.ResolvedAt is not null), i => (i.ResolvedAt!.Value - i.CreatedAt).TotalMinutes);

        List<EntityIncidentBadgeDto> byEntity = open
            .Where(i => !string.IsNullOrWhiteSpace(i.PrimaryEntity))
            .GroupBy(i => i.PrimaryEntity!, StringComparer.OrdinalIgnoreCase)
            .Select(grp =>
            {
                Incident worst = grp.OrderBy(i => i.Severity).ThenByDescending(i => i.CreatedAt).First();
                return new EntityIncidentBadgeDto(
                    worst.PrimaryEntity!,
                    worst.Id.ToString("D"),
                    worst.Key,
                    worst.ExternalLink?.ExternalKey,
                    worst.Severity,
                    worst.Status);
            })
            .ToList();

        List<IncidentListItemDto> urgent = open
            .Where(i => i.Severity is IncidentSeverity.Critical or IncidentSeverity.High)
            .OrderBy(i => i.Severity)
            .ThenByDescending(i => i.CreatedAt)
            .Take(8)
            .Select(i => i.ToListItemDto())
            .ToList();

        return TypedResults.Ok(new IncidentSummaryDto(
            open.Count,
            open.Count(i => i.Severity == IncidentSeverity.Critical),
            open.Count(i => i.Severity == IncidentSeverity.High),
            open.Count(i => string.IsNullOrEmpty(i.AssigneeUserId)),
            mtta,
            mttr,
            byEntity,
            urgent));
    }

    private static async Task<Ok<List<IncidentListItemDto>>> List(
        string? workspace,
        IncidentStatus? status,
        IncidentSeverity? severity,
        string? assignee,
        string? entity,
        string? workflowId,
        string? q,
        MonitoringDbContext db,
        CancellationToken ct)
    {
        IQueryable<Incident> query = db.Incidents.AsNoTracking().Include(i => i.ExternalLink);
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            query = query.Where(i => i.WorkspaceSlug == workspace);
        }
        if (status is { } st)
        {
            query = query.Where(i => i.Status == st);
        }
        if (severity is { } sev)
        {
            query = query.Where(i => i.Severity == sev);
        }
        if (!string.IsNullOrWhiteSpace(assignee))
        {
            query = query.Where(i => i.AssigneeUserId == assignee);
        }
        if (!string.IsNullOrWhiteSpace(entity))
        {
            query = query.Where(i => i.PrimaryEntity == entity);
        }
        if (!string.IsNullOrWhiteSpace(workflowId))
        {
            query = query.Where(i => i.PrimaryWorkflowId == workflowId);
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            string term = q.Trim();
            query = query.Where(i =>
                EF.Functions.ILike(i.Title, $"%{term}%") ||
                EF.Functions.ILike(i.Key, $"%{term}%") ||
                (i.PrimaryEntity != null && EF.Functions.ILike(i.PrimaryEntity, $"%{term}%")));
        }

        List<Incident> rows = await query
            .OrderByDescending(i => i.CreatedAt)
            .Take(200)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return TypedResults.Ok(rows.Select(i => i.ToListItemDto()).ToList());
    }

    private static async Task<Results<Ok<IncidentDetailDto>, NotFound>> Get(Guid id, MonitoringDbContext db, CancellationToken ct)
    {
        Incident? inc = await db.Incidents
            .AsNoTracking()
            .Include(i => i.Evidence)
            .Include(i => i.Timeline)
            .Include(i => i.ExternalLink)
            .FirstOrDefaultAsync(i => i.Id == id, ct)
            .ConfigureAwait(false);
        return inc is null ? TypedResults.NotFound() : TypedResults.Ok(inc.ToDetailDto());
    }

    private static async Task<Results<Created<IncidentDetailDto>, ValidationProblem, Conflict<string>>> Create(
        IncidentCreateInput body,
        ClaimsPrincipal principal,
        MonitoringDbContext db,
        BridgeSyncService sync,
        TimeProvider time,
        CancellationToken ct)
    {
        Checks checks = new Checks()
            .Required("workspaceSlug", body.WorkspaceSlug, 120)
            .Required("title", body.Title, 200)
            .MaxLength("description", body.Description, 16_000)
            .Defined("severity", body.Severity);
        if (!checks.Ok)
        {
            return checks.Problem();
        }

        string slug = body.WorkspaceSlug.Trim();
        IncidentSetting? setting = await ResolveSettingAsync(db, slug, ct).ConfigureAwait(false);
        if (setting is null || !setting.Enabled)
        {
            return TypedResults.Conflict("Incident management is not enabled for this workspace.");
        }

        string? fingerprint = string.IsNullOrWhiteSpace(body.AlertFingerprint) ? null : body.AlertFingerprint.Trim();
        if (fingerprint is not null)
        {
            Incident? existing = await db.Incidents
                .Include(i => i.Evidence)
                .Include(i => i.Timeline)
                .Include(i => i.ExternalLink)
                .FirstOrDefaultAsync(i =>
                    i.WorkspaceSlug == slug &&
                    i.AlertFingerprint == fingerprint &&
                    i.Status != IncidentStatus.Resolved &&
                    i.Status != IncidentStatus.Closed, ct)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return TypedResults.Created($"/api/v1/incidents/{existing.Id:D}", existing.ToDetailDto());
            }
        }

        DateTimeOffset now = time.GetUtcNow();
        AuthUser user = principal.User();
        int nextSeq = (await db.Incidents
            .Where(i => i.WorkspaceSlug == slug)
            .MaxAsync(i => (int?)i.SequenceNumber, ct)
            .ConfigureAwait(false) ?? 0) + 1;

        IncidentEvidenceInput? firstEv = body.Evidence?.FirstOrDefault();
        Incident incident = new()
        {
            Id = Guid.CreateVersion7(),
            SequenceNumber = nextSeq,
            Key = $"INC-{nextSeq}",
            WorkspaceSlug = slug,
            Title = body.Title.Trim(),
            Description = (body.Description ?? string.Empty).Trim(),
            Severity = body.Severity,
            Status = IncidentStatus.Open,
            AssigneeUserId = body.AssigneeUserId,
            AssigneeName = body.AssigneeName,
            ReporterUserId = user.UserId,
            ReporterName = string.IsNullOrWhiteSpace(user.UserName) ? user.UserId : user.UserName,
            PrimaryEntity = firstEv?.Entity,
            PrimaryWorkflowId = firstEv?.WorkflowId,
            AlertFingerprint = fingerprint,
            AutoCreated = body.AutoCreated ?? false,
            TagsJson = Mapping.SerializeJson(body.Tags ?? []),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        if (body.Evidence is { Count: > 0 })
        {
            foreach (IncidentEvidenceInput ev in body.Evidence)
            {
                incident.Evidence.Add(new IncidentEvidence
                {
                    Id = Guid.CreateVersion7(),
                    IncidentId = incident.Id,
                    Kind = ev.Kind,
                    WorkflowId = ev.WorkflowId,
                    Entity = ev.Entity,
                    RuleId = ev.RuleId,
                    RecordId = ev.RecordId,
                    TimeFrom = ev.TimeFrom,
                    TimeTo = ev.TimeTo,
                    Summary = ev.Summary.Trim(),
                    DeepLinkQuery = ev.DeepLinkQuery,
                    CreatedAt = now,
                });
            }
        }

        incident.Timeline.Add(new IncidentTimelineEntry
        {
            Id = Guid.CreateVersion7(),
            IncidentId = incident.Id,
            Kind = TimelineEntryKind.StatusChange,
            AuthorUserId = user.UserId,
            AuthorName = incident.ReporterName,
            Source = "portal",
            Body = $"Opened {incident.Key} ({incident.Severity}).",
            CreatedAt = now,
        });

        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        bool shouldBridge = (body.SyncToBridge ?? true) &&
                            setting.Mode == IncidentMode.Bridged &&
                            setting.DefaultBridgeId is not null;
        if (shouldBridge)
        {
            await sync.EnqueueAsync(incident.Id, setting.DefaultBridgeId!.Value, OutboxOperation.Create, "{}", ct).ConfigureAwait(false);
        }

        return TypedResults.Created($"/api/v1/incidents/{incident.Id:D}", incident.ToDetailDto());
    }

    private static async Task<Results<Ok<IncidentDetailDto>, NotFound, Conflict<string>, ValidationProblem>> Update(
        Guid id,
        IncidentUpdateInput body,
        ClaimsPrincipal principal,
        MonitoringDbContext db,
        BridgeSyncService sync,
        TimeProvider time,
        CancellationToken ct)
    {
        Incident? incident = await db.Incidents
            .Include(i => i.Evidence)
            .Include(i => i.Timeline)
            .Include(i => i.ExternalLink)
            .FirstOrDefaultAsync(i => i.Id == id, ct)
            .ConfigureAwait(false);
        if (incident is null)
        {
            return TypedResults.NotFound();
        }
        if (incident.Version != body.Version)
        {
            return TypedResults.Conflict("Incident was modified by another user.");
        }

        Checks checks = new Checks()
            .MaxLength("title", body.Title, 200)
            .MaxLength("description", body.Description, 16_000);
        if (body.Severity is { } sev)
        {
            checks.Defined("severity", sev);
        }
        if (body.Status is { } st)
        {
            checks.Defined("status", st);
        }
        if (!checks.Ok)
        {
            return checks.Problem();
        }

        DateTimeOffset now = time.GetUtcNow();
        AuthUser user = principal.User();
        string actor = string.IsNullOrWhiteSpace(user.UserName) ? user.UserId : user.UserName;
        bool statusChanged = false;

        if (!string.IsNullOrWhiteSpace(body.Title))
        {
            incident.Title = body.Title.Trim();
        }
        if (body.Description is not null)
        {
            incident.Description = body.Description.Trim();
        }
        if (body.Severity is { } nextSev)
        {
            incident.Severity = nextSev;
        }
        if (body.Tags is not null)
        {
            incident.TagsJson = Mapping.SerializeJson(body.Tags);
        }
        if (body.Status is { } nextStatus && nextStatus != incident.Status)
        {
            IncidentStatus prev = incident.Status;
            incident.Status = nextStatus;
            statusChanged = true;
            if (nextStatus == IncidentStatus.Acknowledged && incident.AcknowledgedAt is null)
            {
                incident.AcknowledgedAt = now;
            }
            if (nextStatus is IncidentStatus.Resolved or IncidentStatus.Closed && incident.ResolvedAt is null)
            {
                incident.ResolvedAt = now;
            }
            incident.Timeline.Add(new IncidentTimelineEntry
            {
                Id = Guid.CreateVersion7(),
                IncidentId = incident.Id,
                Kind = TimelineEntryKind.StatusChange,
                AuthorUserId = user.UserId,
                AuthorName = actor,
                Source = "portal",
                Body = $"Status changed from {prev} to {nextStatus}.",
                CreatedAt = now,
            });
        }
        if (body.AssigneeUserId != incident.AssigneeUserId || body.AssigneeName != incident.AssigneeName)
        {
            incident.AssigneeUserId = body.AssigneeUserId;
            incident.AssigneeName = body.AssigneeName;
            incident.Timeline.Add(new IncidentTimelineEntry
            {
                Id = Guid.CreateVersion7(),
                IncidentId = incident.Id,
                Kind = TimelineEntryKind.Assignment,
                AuthorUserId = user.UserId,
                AuthorName = actor,
                Source = "portal",
                Body = string.IsNullOrWhiteSpace(body.AssigneeName)
                    ? "Cleared assignee."
                    : $"Assigned to {body.AssigneeName}.",
                CreatedAt = now,
            });
        }

        incident.Version++;
        incident.UpdatedAt = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (incident.ExternalLink is { } link)
        {
            await sync.EnqueueAsync(
                incident.Id,
                link.BridgeId,
                statusChanged ? OutboxOperation.Transition : OutboxOperation.Update,
                "{}",
                ct).ConfigureAwait(false);
        }

        return TypedResults.Ok(incident.ToDetailDto());
    }

    private static async Task<Results<NoContent, NotFound>> Delete(Guid id, MonitoringDbContext db, CancellationToken ct)
    {
        Incident? incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return TypedResults.NotFound();
        }
        db.Incidents.Remove(incident);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Created<IncidentTimelineEntryDto>, NotFound, ValidationProblem>> AddComment(
        Guid id,
        IncidentCommentInput body,
        ClaimsPrincipal principal,
        MonitoringDbContext db,
        BridgeSyncService sync,
        TimeProvider time,
        CancellationToken ct)
    {
        Checks checks = new Checks().Required("body", body.Body, 16_000);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        Incident? incident = await db.Incidents.Include(i => i.ExternalLink).FirstOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return TypedResults.NotFound();
        }

        DateTimeOffset now = time.GetUtcNow();
        AuthUser user = principal.User();
        IncidentTimelineEntry entry = new()
        {
            Id = Guid.CreateVersion7(),
            IncidentId = incident.Id,
            Kind = TimelineEntryKind.Comment,
            AuthorUserId = user.UserId,
            AuthorName = string.IsNullOrWhiteSpace(user.UserName) ? user.UserId : user.UserName,
            Source = "portal",
            Body = body.Body.Trim(),
            CreatedAt = now,
        };
        db.IncidentTimeline.Add(entry);
        incident.UpdatedAt = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        if (incident.ExternalLink is { } link)
        {
            await sync.EnqueueAsync(incident.Id, link.BridgeId, OutboxOperation.Comment, $"\"{entry.Id:D}\"", ct).ConfigureAwait(false);
        }

        return TypedResults.Created($"/api/v1/incidents/{incident.Id:D}", entry.ToDto());
    }

    private static async Task<Results<Created<IncidentEvidenceDto>, NotFound, ValidationProblem>> AddEvidence(
        Guid id,
        IncidentEvidenceInput body,
        MonitoringDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        Checks checks = new Checks().Defined("kind", body.Kind).Required("summary", body.Summary, 500);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        Incident? incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false);
        if (incident is null)
        {
            return TypedResults.NotFound();
        }

        DateTimeOffset now = time.GetUtcNow();
        IncidentEvidence ev = new()
        {
            Id = Guid.CreateVersion7(),
            IncidentId = incident.Id,
            Kind = body.Kind,
            WorkflowId = body.WorkflowId,
            Entity = body.Entity,
            RuleId = body.RuleId,
            RecordId = body.RecordId,
            TimeFrom = body.TimeFrom,
            TimeTo = body.TimeTo,
            Summary = body.Summary.Trim(),
            DeepLinkQuery = body.DeepLinkQuery,
            CreatedAt = now,
        };
        db.IncidentEvidence.Add(ev);
        if (string.IsNullOrWhiteSpace(incident.PrimaryEntity) && !string.IsNullOrWhiteSpace(ev.Entity))
        {
            incident.PrimaryEntity = ev.Entity;
        }
        incident.UpdatedAt = now;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TypedResults.Created($"/api/v1/incidents/{incident.Id:D}/evidence/{ev.Id:D}", ev.ToDto());
    }

    private static async Task<Results<NoContent, NotFound>> DeleteEvidence(
        Guid id,
        Guid evidenceId,
        MonitoringDbContext db,
        CancellationToken ct)
    {
        IncidentEvidence? ev = await db.IncidentEvidence
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.IncidentId == id, ct)
            .ConfigureAwait(false);
        if (ev is null)
        {
            return TypedResults.NotFound();
        }
        db.IncidentEvidence.Remove(ev);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<IncidentDetailDto>, NotFound>> SyncNow(
        Guid id,
        BridgeSyncService sync,
        CancellationToken ct)
    {
        Incident? inc = await sync.SyncIncidentNowAsync(id, ct).ConfigureAwait(false);
        return inc is null ? TypedResults.NotFound() : TypedResults.Ok(inc.ToDetailDto());
    }

    private static double? AverageMinutes<T>(IEnumerable<T> items, Func<T, double> selector)
    {
        double sum = 0;
        int count = 0;
        foreach (T item in items)
        {
            sum += Math.Max(0, selector(item));
            count++;
        }
        return count == 0 ? null : Math.Round(sum / count, 1);
    }
}
