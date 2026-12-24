# fbmcp-crud monitoring API

Opt-in incident management API for the Monitoring portal in `daph`.

- **Opt-in:** disabled by default until an admin enables it via `PUT /api/v1/incidents/config` (global or per workspace)
  and selects `native` or `bridged` mode.
- **Unified canonical model:** `daph` reads and writes one canonical incident schema (`Incident`, `IncidentEvidence`,
  `IncidentTimelineEntry`) regardless of whether incidents are native or bridged.
- **Pluggable bridges (`IIncidentBridge`):** includes a Jira Cloud / Data Center adapter (`JiraIncidentBridge`) and a
  generic HMAC-SHA256 webhook adapter (`WebhookIncidentBridge`), backed by a transactional `SyncOutbox` worker and
  encrypted-at-rest credentials (`IDataProtectionProvider`).

## Build and test

```sh
dotnet test monitoring/Fbmcp.Crud.Monitoring.slnx
dotnet run --project monitoring/src/Fbmcp.Crud.Monitoring.Api
```
