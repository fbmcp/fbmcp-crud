# Monitoring ITSM Bridges

`monitoring/src/Fbmcp.Crud.Monitoring.Api/BridgeEndpoints.cs` and `Bridges/` provide outbound and inbound synchronization between `Fbmcp.Crud.Monitoring.Api` incidents and external ITSM systems.

## Configuration

| Key | Default | Purpose |
| --- | --- | --- |
| `Incidents:PortalBaseUrl` | `""` | Base URL used to build deep links back to `daph` (`/w/{workspaceSlug}/incidents/{id}`) in outbound Jira descriptions and webhook payloads. |
| `Incidents:PublicUrl` | `""` | Address at which Jira and other systems reach the webhooks. The settings page shows it with each bridge; empty: it shows none. |
| `Incidents:OutboxPollSeconds` | `5` | Interval (minimum 1 second) at which `OutboxWorker` drains `sync_outbox`. |
| `Incidents:KeysDir` | unset | Optional filesystem directory for ASP.NET Core Data Protection key persistence (`PersistKeysToFileSystem`). |

## Data Model (`MonitoringDbContext`)

- `bridges` (`BridgeConnection`): `Id`, `Name` (max 120), `Provider` (`jira`, `webhook`, `servicenow`, `pagerduty`), `WorkspaceSlug`, `BaseUrl` (http/https, max 500), `AuthType` (default `"basic_api_token"`), `Username`, `EncryptedSecret`, `ProjectKey`, `IssueType`, `SyncDirection` (`outbound_only`, `bidirectional`), `PollingIntervalSeconds` (30–86,400, default 180), `WebhookSecretHash`, `Enabled`, `StatusMapJson`, `SeverityMapJson`, timestamps.
- `external_links` (`ExternalIssueLink`): 1:1 with `Incident` (`IncidentId` unique index), linked to `BridgeConnection`. Tracks `Provider`, `ExternalId`, `ExternalKey`, `ExternalUrl`, `ExternalStatusRaw`, `SyncState` (`synced`, `pending`, `conflict`, `failed`), `LastSyncedAt`, `LastSyncError`, `RetryCount`.
- `sync_outbox` (`SyncOutboxItem`): Transactional outbox rows (`IncidentId`, `BridgeId`, `Operation` [`create`, `update`, `transition`, `comment`], `PayloadJson`, `Status` [`pending`, `completed`, `failed`], `Attempts`, `NextAttemptAt`, `LastError`, `CreatedAt`). Indexed on `(Status, NextAttemptAt)`.

## Secret Encryption and Signature Verification (`SecretProtector`)

- Uses ASP.NET Core Data Protection (`ApplicationName = "fbmcp-crud-monitoring"`, purpose `"fbmcp-crud.monitoring.bridge-secrets.v1"`) to encrypt `BridgeConnection.EncryptedSecret` before saving and decrypt it in memory during sync/webhook verification.
- `BridgeConnectionDto` never returns the secret; it exposes `HasCredentials` (`bool`). Updating a bridge without providing `Secret` preserves the existing encrypted secret.
- Provides `ComputeHmacSha256Hex(secret, payload)` and `FixedTimeEqualsHex(expectedHex, actualHex)` (strips optional `sha256=` prefix and compares via `CryptographicOperations.FixedTimeEquals`).

## Registered Bridge Adapters (`BridgeRegistry`)

`Program.cs` registers two `IIncidentBridge` implementations (both using the `"incident-bridge"` `HttpClient` with a 15-second timeout):

### 1. `JiraIncidentBridge` (`BridgeProvider.Jira`)
- **Auth**: `Bearer` token when `AuthType` is `"pat"` or `"oauth2"`; otherwise HTTP `Basic` with `{Username}:{secret}`.
- **Test connection**: Calls `GET rest/api/3/project/{projectKey}/statuses` (or `GET rest/api/3/myself` if `ProjectKey` is empty) and returns discovered statuses plus `["Highest", "High", "Medium", "Low"]`.
- **Create issue**: `POST rest/api/3/issue` with Atlassian Document Format (ADF) description containing the incident description, portal link, and evidence summaries; maps severity via `SeverityMapJson` (default `"High"`).
- **Update/Transition**: Looks up `StatusMapJson` for the incident status, queries `GET rest/api/3/issue/{id}/transitions`, finds a matching transition by target status or transition name, and posts to `POST rest/api/3/issue/{id}/transitions`.
- **Add comment**: `POST rest/api/3/issue/{id}/comment` with ADF body prefixed by `[{AuthorName} via Monitoring Portal] `.
- **Fetch issue**: `GET rest/api/3/issue/{id}?fields=status,assignee` and reverse-maps remote status using `StatusMapJson`.
- **Inbound webhook**: Verifies `X-Hub-Signature` or `X-Fbmcp-Signature` with the bridge's secret (a bridge without a secret takes no webhooks) and parses `issue.id`, `issue.key`, `issue.fields.status.name`, and `comment` (`id`, `author.displayName`, `body`).

### 2. `WebhookIncidentBridge` (`BridgeProvider.Webhook`)
- **Auth**: Signs outbound JSON POST bodies with `X-Fbmcp-Signature: sha256=<hex>` when a secret is configured.
- **Events**:
  - `bridge.test`: `{ event, bridgeId }`
  - `incident.created`: `{ event, incident, portalUrl }` (parses optional `externalId`, `externalKey`, `externalUrl` from 2xx JSON response; falls back to incident ID/key)
  - `incident.updated`: `{ event, externalId, externalKey, incident }`
  - `incident.commented`: `{ event, externalId, externalKey, comment }`
- **Fetch issue**: Returns `null` (push-only).
- **Inbound webhook**: Verifies `X-Fbmcp-Signature` with the bridge's secret (a bridge without a secret takes no webhooks) and parses `externalId`, `externalKey`, `status` (mapped via `StatusMapJson` or direct `IncidentStatus` enum parse), `commentId`, `author`, and `comment`.

For `BridgeProvider` values without a registered adapter in `BridgeRegistry`, `Resolve` returns `null`, `testBridge` returns `Ok = false`, and outbox items are marked `Failed`.

## Outbox Processing and Loop Prevention (`BridgeSyncService` & `OutboxWorker`)

- `OutboxWorker` calls `BridgeSyncService.ProcessPendingOutboxAsync` every `Incidents:OutboxPollSeconds` seconds, processing up to 20 due `Pending` items per tick.
- Failed HTTP/timeout/invalid-operation calls increment `Attempts` and schedule exponential backoff (`2^Attempts * 5` seconds) up to `MaxAttempts = 5`, after which the outbox item and `ExternalIssueLink.SyncState` are marked `Failed`.
- Inbound webhooks (`HandleWebhookAsync`) update `Incident.Status`, set `AcknowledgedAt`/`ResolvedAt` as appropriate, append `status_change` and `comment` timeline entries, and prevent echo loops by ignoring comments containing `" via Monitoring Portal]"` or matching an already-ingested `ExternalCommentId`.

## Endpoints

### Admin Management (`/api/v1/incidents/bridges`, requires `alerting.manage`, which only admins have)
- `GET /incidents/bridges` (`listBridges`) — Lists bridges ordered by `Name`, including computed `webhookUrl`.
- `POST /incidents/bridges` (`createBridge`) — Validates and creates a bridge connection.
- `PUT /incidents/bridges/{bridgeId:guid}` (`updateBridge`) — Updates a bridge connection.
- `DELETE /incidents/bridges/{bridgeId:guid}` (`deleteBridge`) — Deletes a bridge connection (cascades to `external_links`, sets `IncidentSetting.DefaultBridgeId` to `NULL`).
- `POST /incidents/bridges/{bridgeId:guid}/test` (`testBridge`) — Calls `IIncidentBridge.TestConnectionAsync`.

### Inbound Webhook
- `POST /api/v1/incidents/bridges/{bridgeId:guid}/webhook` — Mapped directly on `WebApplication` with `AllowAnonymous` and excluded from OpenAPI. Returns `200 OK` if accepted or `401 Unauthorized` if the bridge is missing/disabled or signature/payload validation fails.
