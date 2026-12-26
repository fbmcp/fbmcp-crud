// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace Fbmcp.Crud.Monitoring.Data;

public enum IncidentStatus
{
    Open,
    Acknowledged,
    Investigating,
    Mitigated,
    Resolved,
    Closed,
}

public enum IncidentSeverity
{
    Critical,
    High,
    Medium,
    Low,
}

public enum IncidentMode
{
    Disabled,
    Native,
    Bridged,
}

public enum BridgeProvider
{
    Jira,
    Webhook,
    Servicenow,
    Pagerduty,
}

public enum SyncState
{
    Synced,
    Pending,
    Conflict,
    Failed,
}

public enum SyncDirection
{
    [JsonStringEnumMemberName("outbound_only")]
    OutboundOnly,
    Bidirectional,
}

public enum EvidenceKind
{
    [JsonStringEnumMemberName("attention_signal")]
    AttentionSignal,
    Terminal,
    Rule,
    [JsonStringEnumMemberName("ml_anomaly")]
    MlAnomaly,
    Record,
    Run,
    Workflow,
}

public enum TimelineEntryKind
{
    Comment,
    [JsonStringEnumMemberName("status_change")]
    StatusChange,
    Assignment,
    [JsonStringEnumMemberName("evidence_added")]
    EvidenceAdded,
    [JsonStringEnumMemberName("bridge_sync")]
    BridgeSync,
}

public enum OutboxOperation
{
    Create,
    Update,
    Transition,
    Comment,
}

public enum OutboxStatus
{
    Pending,
    Completed,
    Failed,
}

/// <summary>Opt-in configuration, global (WorkspaceSlug == "") or per Monitoring workspace.</summary>
public sealed class IncidentSetting
{
    public Guid Id { get; set; }
    /// <summary>Empty string means global default across Monitoring workspaces.</summary>
    public string WorkspaceSlug { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public IncidentMode Mode { get; set; } = IncidentMode.Disabled;
    public Guid? DefaultBridgeId { get; set; }
    public BridgeConnection? DefaultBridge { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>A canonical Monitoring incident, managed natively or bridged to an external ITSM system.</summary>
public sealed class Incident
{
    public Guid Id { get; set; }
    public int SequenceNumber { get; set; }
    public string Key { get; set; } = string.Empty;
    public string WorkspaceSlug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public IncidentSeverity Severity { get; set; } = IncidentSeverity.High;
    public IncidentStatus Status { get; set; } = IncidentStatus.Open;
    public string? AssigneeUserId { get; set; }
    public string? AssigneeName { get; set; }
    public string? ReporterUserId { get; set; }
    public string ReporterName { get; set; } = string.Empty;
    public string? PrimaryEntity { get; set; }
    public string? PrimaryWorkflowId { get; set; }
    public string? AlertFingerprint { get; set; }
    public bool AutoCreated { get; set; }
    public string TagsJson { get; set; } = "[]";
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    public List<IncidentEvidence> Evidence { get; } = [];
    public List<IncidentTimelineEntry> Timeline { get; } = [];
    public ExternalIssueLink? ExternalLink { get; set; }
}

/// <summary>Monitoring context attached to an incident, with a deep-link back into daph.</summary>
public sealed class IncidentEvidence
{
    public Guid Id { get; set; }
    public Guid IncidentId { get; set; }
    public Incident Incident { get; set; } = null!;
    public EvidenceKind Kind { get; set; }
    public string? WorkflowId { get; set; }
    public string? Entity { get; set; }
    public string? RuleId { get; set; }
    public string? RecordId { get; set; }
    public DateTimeOffset? TimeFrom { get; set; }
    public DateTimeOffset? TimeTo { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? DeepLinkQuery { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One chronological entry in an incident's unified activity timeline.</summary>
public sealed class IncidentTimelineEntry
{
    public Guid Id { get; set; }
    public Guid IncidentId { get; set; }
    public Incident Incident { get; set; } = null!;
    public TimelineEntryKind Kind { get; set; }
    public string? AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    /// <summary>"portal", "jira", "webhook", "system", etc.</summary>
    public string Source { get; set; } = "portal";
    public string Body { get; set; } = string.Empty;
    public string? ExternalCommentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>An external ITSM bridge (Jira, Webhook, ServiceNow, PagerDuty). Credentials are encrypted at rest.</summary>
public sealed class BridgeConnection
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public BridgeProvider Provider { get; set; }
    public string? WorkspaceSlug { get; set; }
    public string BaseUrl { get; set; } = string.Empty;
    public string AuthType { get; set; } = "basic_api_token";
    public string? Username { get; set; }
    public string? EncryptedSecret { get; set; }
    public string? ProjectKey { get; set; }
    public string? IssueType { get; set; }
    public SyncDirection SyncDirection { get; set; } = SyncDirection.Bidirectional;
    public int PollingIntervalSeconds { get; set; } = 180;
    public string? WebhookSecretHash { get; set; }
    public bool Enabled { get; set; } = true;
    public string StatusMapJson { get; set; } = "{}";
    public string SeverityMapJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Links a canonical Incident to its external issue (e.g. Jira OPS-412).</summary>
public sealed class ExternalIssueLink
{
    public Guid Id { get; set; }
    public Guid IncidentId { get; set; }
    public Incident Incident { get; set; } = null!;
    public Guid BridgeId { get; set; }
    public BridgeConnection Bridge { get; set; } = null!;
    public BridgeProvider Provider { get; set; }
    public string ExternalId { get; set; } = string.Empty;
    public string ExternalKey { get; set; } = string.Empty;
    public string? ExternalUrl { get; set; }
    public string? ExternalStatusRaw { get; set; }
    public SyncState SyncState { get; set; } = SyncState.Pending;
    public DateTimeOffset? LastSyncedAt { get; set; }
    public string? LastSyncError { get; set; }
    public int RetryCount { get; set; }
}

/// <summary>Transactional outbox item for resilient outbound sync to external bridges.</summary>
public sealed class SyncOutboxItem
{
    public Guid Id { get; set; }
    public Guid IncidentId { get; set; }
    public Guid BridgeId { get; set; }
    public OutboxOperation Operation { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
