# Monitoring Incidents API

`monitoring/` (`Fbmcp.Crud.Monitoring.Api` and `Fbmcp.Crud.Monitoring.Data`) provides workspace-scoped incident management for the Monitoring portal and automated incident creation from `fbmcp-c`.

## Data Model (`MonitoringDbContext`)

Tables (snake_case):

- `incident_settings`: Opt-in configuration per workspace (`WorkspaceSlug == ""` is the global fallback). Unique index on `WorkspaceSlug`. Stores `Enabled`, `Mode` (`disabled`, `native`, `bridged`), `DefaultBridgeId` (`ON DELETE SET NULL`), `UpdatedAt`, `UpdatedBy`.
- `incidents`: Canonical incidents with `Id`, `SequenceNumber`, `Key` (`INC-<n>` per workspace, unique index on `(WorkspaceSlug, Key)`), `WorkspaceSlug`, `Title` (max 200), `Description` (max 16000), `Severity` (`critical`, `high`, `medium`, `low`), `Status` (`open`, `acknowledged`, `investigating`, `mitigated`, `resolved`, `closed`), `AssigneeUserId`, `AssigneeName`, `ReporterUserId`, `ReporterName`, `PrimaryEntity`, `PrimaryWorkflowId`, `AlertFingerprint` (max 64, indexed with `WorkspaceSlug`), `AutoCreated`, `TagsJson`, `Version` (EF Core concurrency token), `CreatedAt`, `UpdatedAt`, `AcknowledgedAt`, `ResolvedAt`.
- `incident_evidence`: Attached monitoring context (`Kind`: `attention_signal`, `terminal`, `rule`, `ml_anomaly`, `record`, `run`, `workflow`, plus `WorkflowId`, `Entity`, `RuleId`, `RecordId`, `TimeFrom`, `TimeTo`, `Summary`, `DeepLinkQuery`). Cascades on incident delete.
- `incident_timeline`: Chronological activity log (`Kind`: `comment`, `status_change`, `assignment`, `evidence_added`, `bridge_sync`, plus `AuthorUserId`, `AuthorName`, `Source`, `Body`, `ExternalCommentId`, `CreatedAt`). Cascades on incident delete.

## Permissions

Every role has `operations.read`. Operators and admins have `operations.manage`. Only admins have `alerting.manage`. The list is `Calls.ByOperation`.

| Permission | Endpoints |
| --- | --- |
| `operations.read` | `GET /incidents/config`, `GET /incidents/summary`, `GET /incidents`, `GET /incidents/{id}` |
| `operations.manage` | `POST /incidents`, `PATCH /incidents/{id}`, `POST /incidents/{id}/comments`, `POST /incidents/{id}/evidence`, `DELETE /incidents/{id}/evidence/{evidenceId}`, `POST /incidents/{id}/sync` |
| `alerting.manage` | `PUT /incidents/config`, `DELETE /incidents/{id}` |

## Endpoints (`/api/v1/incidents`)

### Configuration
- `GET /incidents/config?workspace={slug}` (`getIncidentConfig`) — Resolves the workspace setting, falling back to the global setting (`WorkspaceSlug == ""`), or returns `Enabled = false, Mode = Disabled` if unconfigured.
- `PUT /incidents/config` (`updateIncidentConfig`) — Creates or updates the global (`workspaceSlug` empty/null) or workspace-specific setting. `DefaultBridgeId` is retained only when `Enabled == true` and `Mode == Bridged`.

### Summary and Listing
- `GET /incidents/summary?workspace={slug}` (`getIncidentSummary`) — Returns:
  - Counts of open (`Status` not `Resolved`/`Closed`), critical, high, and unassigned incidents.
  - `mttaMinutes`: average minutes from `CreatedAt` to `AcknowledgedAt` (rounded to 1 decimal, `null` if none).
  - `mttrMinutes`: average minutes from `CreatedAt` to `ResolvedAt` (rounded to 1 decimal, `null` if none).
  - `activeByEntity`: worst-severity (then newest) open incident per `PrimaryEntity`.
  - `urgent`: up to 8 open `Critical`/`High` incidents ordered by severity, then newest first.
- `GET /incidents` (`listIncidents`) — Filters by optional `workspace`, `status`, `severity`, `assignee`, `entity`, `workflowId`, and case-insensitive substring `q` (matches `Title`, `Key`, `PrimaryEntity` via `EF.Functions.ILike`). Returns up to 200 items ordered by `CreatedAt` descending.
- `GET /incidents/{id:guid}` (`getIncident`) — Returns `IncidentDetailDto` with ordered `Evidence`, ordered `Timeline`, and optional `ExternalIssueLinkDto`.

### Incident Lifecycle
- `POST /incidents` (`createIncident`):
  - Requires incident management to be enabled for the target workspace (or globally); otherwise returns `409 Conflict`.
  - **Alert deduplication**: If `alertFingerprint` is provided and an open (not `Resolved` or `Closed`) incident with the same `(WorkspaceSlug, AlertFingerprint)` already exists, returns `201 Created` pointing to the existing incident without creating a duplicate.
  - Assigns `SequenceNumber = max + 1` within the workspace and `Key = "INC-{nextSeq}"`, sets `PrimaryEntity` and `PrimaryWorkflowId` from the first evidence item, adds an initial `status_change` timeline entry, and enqueues an outbox `Create` operation if `(syncToBridge ?? true)` and the resolved setting is `Bridged` with a `DefaultBridgeId`.
- `PATCH /incidents/{id:guid}` (`updateIncident`):
  - Checks optimistic concurrency (`incident.Version == body.Version`); returns `409 Conflict` on mismatch.
  - Updates `Title`, `Description`, `Severity`, `Tags`, `Status`, `AssigneeUserId`/`AssigneeName`.
  - Records `AcknowledgedAt` on first transition to `Acknowledged`, `ResolvedAt` on first transition to `Resolved`/`Closed`, appends `status_change` and/or `assignment` timeline entries, increments `Version`, and enqueues an outbox `Transition` (if status changed) or `Update` when `ExternalLink` exists.
- `/internal/v1/incidents`: the same create, read, update and comment calls for `fbmcp-c`'s alerts, by its certificate. No user is behind them; the incidents are from "Alert rules". It is not in the OpenAPI document.
- `DELETE /incidents/{id:guid}` (`deleteIncident`) — Deletes an incident and its dependent rows (`204 No Content`).

### Comments, Evidence, and Manual Sync
- `POST /incidents/{id:guid}/comments` (`addIncidentComment`) — Adds a `comment` timeline entry (`Source = "portal"`, body max 16,000 chars) and enqueues an outbox `Comment` operation if linked to a bridge.
- `POST /incidents/{id:guid}/evidence` (`addIncidentEvidence`) — Attaches an `IncidentEvidence` item (summary max 500 chars) and populates `Incident.PrimaryEntity` if currently empty.
- `DELETE /incidents/{id:guid}/evidence/{evidenceId:guid}` (`deleteIncidentEvidence`) — Removes an evidence item (`204 No Content`).
- `POST /incidents/{id:guid}/sync` (`syncIncident`) — Flushes pending/failed outbox items for the incident immediately and, for bidirectional bridges, pulls the latest remote status snapshot.
