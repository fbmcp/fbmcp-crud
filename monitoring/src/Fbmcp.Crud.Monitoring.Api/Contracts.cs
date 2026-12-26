// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Crud.Monitoring.Data;

namespace Fbmcp.Crud.Monitoring.Api;

public sealed record IncidentConfigDto(
    bool Enabled,
    IncidentMode Mode,
    string? WorkspaceSlug,
    string? DefaultBridgeId,
    string? DefaultBridgeName,
    BridgeProvider? DefaultBridgeProvider);

public sealed record IncidentConfigInput(
    string? WorkspaceSlug,
    bool Enabled,
    IncidentMode Mode,
    string? DefaultBridgeId);

public sealed record EntityIncidentBadgeDto(
    string Entity,
    string IncidentId,
    string Key,
    string? ExternalKey,
    IncidentSeverity Severity,
    IncidentStatus Status);

public sealed record ExternalIssueLinkDto(
    string BridgeId,
    BridgeProvider Provider,
    string ExternalId,
    string ExternalKey,
    string? ExternalUrl,
    string? ExternalStatusRaw,
    SyncState SyncState,
    DateTimeOffset? LastSyncedAt,
    string? LastSyncError);

public sealed record IncidentListItemDto(
    string Id,
    string Key,
    string WorkspaceSlug,
    string Title,
    IncidentSeverity Severity,
    IncidentStatus Status,
    string? AssigneeUserId,
    string? AssigneeName,
    string? PrimaryEntity,
    string? PrimaryWorkflowId,
    List<string> Tags,
    ExternalIssueLinkDto? External,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? AlertFingerprint = null,
    bool AutoCreated = false);

public sealed record IncidentSummaryDto(
    int OpenCount,
    int CriticalCount,
    int HighCount,
    int UnassignedCount,
    double? MttaMinutes,
    double? MttrMinutes,
    List<EntityIncidentBadgeDto> ActiveByEntity,
    List<IncidentListItemDto> Urgent);

public sealed record IncidentEvidenceInput(
    EvidenceKind Kind,
    string? WorkflowId,
    string? Entity,
    string? RuleId,
    string? RecordId,
    DateTimeOffset? TimeFrom,
    DateTimeOffset? TimeTo,
    string Summary,
    string? DeepLinkQuery);

public sealed record IncidentEvidenceDto(
    string Id,
    EvidenceKind Kind,
    string? WorkflowId,
    string? Entity,
    string? RuleId,
    string? RecordId,
    DateTimeOffset? TimeFrom,
    DateTimeOffset? TimeTo,
    string Summary,
    string? DeepLinkQuery,
    DateTimeOffset CreatedAt);

public sealed record IncidentTimelineEntryDto(
    string Id,
    TimelineEntryKind Kind,
    string? AuthorUserId,
    string AuthorName,
    string Source,
    string Body,
    DateTimeOffset CreatedAt);

public sealed record IncidentDetailDto(
    string Id,
    string Key,
    string WorkspaceSlug,
    string Title,
    string Description,
    IncidentSeverity Severity,
    IncidentStatus Status,
    string? AssigneeUserId,
    string? AssigneeName,
    string? ReporterUserId,
    string ReporterName,
    List<string> Tags,
    int Version,
    ExternalIssueLinkDto? External,
    List<IncidentEvidenceDto> Evidence,
    List<IncidentTimelineEntryDto> Timeline,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? AcknowledgedAt,
    DateTimeOffset? ResolvedAt,
    string? AlertFingerprint = null,
    bool AutoCreated = false);

public sealed record IncidentCreateInput(
    string WorkspaceSlug,
    string Title,
    string? Description,
    IncidentSeverity Severity,
    string? AssigneeUserId,
    string? AssigneeName,
    List<string>? Tags,
    bool? SyncToBridge,
    List<IncidentEvidenceInput>? Evidence,
    string? AlertFingerprint = null,
    bool? AutoCreated = null);

public sealed record IncidentUpdateInput(
    int Version,
    string? Title,
    string? Description,
    IncidentSeverity? Severity,
    IncidentStatus? Status,
    string? AssigneeUserId,
    string? AssigneeName,
    List<string>? Tags);

public sealed record IncidentCommentInput(string Body);

public sealed record BridgeConnectionDto(
    string Id,
    string Name,
    BridgeProvider Provider,
    string? WorkspaceSlug,
    string BaseUrl,
    string AuthType,
    string? Username,
    bool HasCredentials,
    string? ProjectKey,
    string? IssueType,
    SyncDirection SyncDirection,
    int PollingIntervalSeconds,
    string? WebhookUrl,
    bool Enabled,
    Dictionary<string, string> StatusMap,
    Dictionary<string, string> SeverityMap);

public sealed record BridgeConnectionInput(
    string Name,
    BridgeProvider Provider,
    string? WorkspaceSlug,
    string BaseUrl,
    string AuthType,
    string? Username,
    string? Secret,
    string? ProjectKey,
    string? IssueType,
    SyncDirection SyncDirection,
    int PollingIntervalSeconds,
    bool Enabled,
    Dictionary<string, string> StatusMap,
    Dictionary<string, string> SeverityMap);

public sealed record BridgeTestResultDto(
    bool Ok,
    string Message,
    List<string> AvailableStatuses,
    List<string> AvailablePriorities);

internal static class Mapping
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static List<string> ParseTags(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static Dictionary<string, string> ParseMap(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static string SerializeJson<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static ExternalIssueLinkDto? ToDto(this ExternalIssueLink? link) =>
        link is null
            ? null
            : new ExternalIssueLinkDto(
                link.BridgeId.ToString("D"),
                link.Provider,
                link.ExternalId,
                link.ExternalKey,
                link.ExternalUrl,
                link.ExternalStatusRaw,
                link.SyncState,
                link.LastSyncedAt,
                link.LastSyncError);

    public static IncidentListItemDto ToListItemDto(this Incident i) =>
        new(
            i.Id.ToString("D"),
            i.Key,
            i.WorkspaceSlug,
            i.Title,
            i.Severity,
            i.Status,
            i.AssigneeUserId,
            i.AssigneeName,
            i.PrimaryEntity,
            i.PrimaryWorkflowId,
            ParseTags(i.TagsJson),
            i.ExternalLink.ToDto(),
            i.CreatedAt,
            i.UpdatedAt,
            i.AlertFingerprint,
            i.AutoCreated);

    public static IncidentEvidenceDto ToDto(this IncidentEvidence e) =>
        new(
            e.Id.ToString("D"),
            e.Kind,
            e.WorkflowId,
            e.Entity,
            e.RuleId,
            e.RecordId,
            e.TimeFrom,
            e.TimeTo,
            e.Summary,
            e.DeepLinkQuery,
            e.CreatedAt);

    public static IncidentTimelineEntryDto ToDto(this IncidentTimelineEntry t) =>
        new(
            t.Id.ToString("D"),
            t.Kind,
            t.AuthorUserId,
            t.AuthorName,
            t.Source,
            t.Body,
            t.CreatedAt);

    public static IncidentDetailDto ToDetailDto(this Incident i) =>
        new(
            i.Id.ToString("D"),
            i.Key,
            i.WorkspaceSlug,
            i.Title,
            i.Description,
            i.Severity,
            i.Status,
            i.AssigneeUserId,
            i.AssigneeName,
            i.ReporterUserId,
            i.ReporterName,
            ParseTags(i.TagsJson),
            i.Version,
            i.ExternalLink.ToDto(),
            [.. i.Evidence.OrderBy(e => e.CreatedAt).Select(e => e.ToDto())],
            [.. i.Timeline.OrderBy(t => t.CreatedAt).Select(t => t.ToDto())],
            i.CreatedAt,
            i.UpdatedAt,
            i.AcknowledgedAt,
            i.ResolvedAt,
            i.AlertFingerprint,
            i.AutoCreated);

    public static BridgeConnectionDto ToDto(this BridgeConnection b, string? webhookBaseUrl) =>
        new(
            b.Id.ToString("D"),
            b.Name,
            b.Provider,
            b.WorkspaceSlug,
            b.BaseUrl,
            b.AuthType,
            b.Username,
            !string.IsNullOrEmpty(b.EncryptedSecret),
            b.ProjectKey,
            b.IssueType,
            b.SyncDirection,
            b.PollingIntervalSeconds,
            webhookBaseUrl is null ? null : $"{webhookBaseUrl.TrimEnd('/')}/api/v1/incidents/bridges/{b.Id:D}/webhook",
            b.Enabled,
            ParseMap(b.StatusMapJson),
            ParseMap(b.SeverityMapJson));
}
