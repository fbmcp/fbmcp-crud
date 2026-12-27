# System Architecture

`fbmcp-crud` provides the domain-specific CRUD APIs in Layer 3 of `fbmcp-suite`. While `fbmcp-c` stores ingested telemetry, rules, and analytics, `fbmcp-crud` stores operator-managed domain records (real-estate portfolios, monitoring incidents, hotel reference data, and school records) in dedicated PostgreSQL databases.

## Suite Topology

```mermaid
flowchart LR
    Browser["daph (Angular SPA)<br/>edge:8080 / host:4200"]
    Proxy["Caddy Reverse Proxy<br/>edge:80/443"]
    Auth["fbmcp-a<br/>auth:5120"]
    KC["Keycloak 26.4<br/>realms/fbmcp"]
    Core["fbmcp-c<br/>edge/app/data:5080"]
    HousesMcp["fbmcp-houses-mcp<br/>edge/app:5140"]
    Assist["fbmcp-assist<br/>edge/app:5100"]

    RE["fbmcp-crud-real-estate<br/>edge/app/data:5130"]
    MON["fbmcp-crud-monitoring<br/>edge/app/data:5130 (host 5131)"]
    PG["PostgreSQL 17<br/>data:5432"]

    Channex["Channex API<br/>(Optional HTTPS)"]
    Models["Model servers for reviews<br/>(Optional, OpenAI-compatible)"]
    ITSM["Jira / Webhook ITSM<br/>(Optional HTTP/HTTPS)"]

    Proxy --> Browser
    Proxy --> RE
    Proxy --> MON
    Browser -->|CRUD_URL| RE
    Browser -->|INCIDENTS_URL| MON
    Assist -->|MCP| HousesMcp
    HousesMcp -->|Token exchange| Auth
    HousesMcp -->|Bearer fbmcp-crud| RE
    Core -->|Auto-incidents| MON

    RE -->|Introspect bearer| Auth
    MON -->|Introspect bearer| Auth
    Auth --> KC

    RE --> PG
    MON --> PG
    RE <--> Channex
    RE -->|Reviews| Models
    MON <--> ITSM
```

## Deployed Verticals and Ports

| Service / Vertical | Container Port | Host Port (`fbmcp-docker`) | PostgreSQL Database | Init / Migration Service |
| --- | --- | --- | --- | --- |
| `fbmcp-crud-real-estate` | `5130` | `5130` | `fbmcp_crud_real_estate` | `fbmcp-crud-db` |
| `fbmcp-crud-monitoring` | `5130` | `5131` | `fbmcp_crud_monitoring` | `fbmcp-crud-monitoring-db` |
| `hotels` (`Fbmcp.Crud.Hotels.Api`) | configurable | — | `fbmcp_crud_hotels` | `Database:MigrateOnStartup` |
| `schools` (`Fbmcp.Crud.Schools.Api`) | configurable | — | `fbmcp_crud_schools` | `Database:MigrateOnStartup` |

## Authentication Flow (`fbmcp-a` and Keycloak)

All `fbmcp-crud` verticals authenticate incoming HTTP requests through `Fbmcp.Auth.Client` against `fbmcp-a` (`http://fbmcp-a:5120` in Docker, `http://localhost:5120` locally):

1. End users sign in to Keycloak (`realms/fbmcp`, client `fbmcp-portal`) via `daph` and receive an access token.
2. `daph` sends bearer tokens to `fbmcp-crud-real-estate` (`CRUD_URL`) and `fbmcp-crud-monitoring` (`INCIDENTS_URL`).
3. `fbmcp-houses-mcp` receives MCP tokens (`fbmcp-mcp` audience) from `fbmcp-assist` and uses RFC 8693 token exchange via `fbmcp-a` to obtain tokens scoped for audience `fbmcp-crud` before calling `fbmcp-crud-real-estate`.
4. Each `fbmcp-crud` API calls `fbmcp-a` using `Auth:ServiceSecret` and validates that the token carries audience `fbmcp-crud` (`Auth:Audience`).
5. `fbmcp-a` returns the user subject (`UserId`), username, and Keycloak roles (`Viewer`, `Operator`, `Admin`), which `Fbmcp.Crud.Hosting` and endpoint policies enforce.

## Consumers and External Integrations

### `real-estate` (`fbmcp-crud-real-estate`)

- **`daph`**: Calls `/api/v1/houses`, bookings, tenancies, prices, maintenance, ledger, calendar, portfolio summaries, and channel endpoints. `daph` generates its TypeScript client from `real-estate/docs/api/real-estate.openapi.json`.
- **`fbmcp-houses-mcp`** (`fbmcp-ai/domains/real-estate/mcp/fbmcp-houses-mcp`, port `5140`): Read-only MCP server used by `fbmcp-assist` to query a user's houses, stays, and summaries from `fbmcp-crud-real-estate`.
- **`fbmcp-c` market data link**: `House.PlaceId` stores a place identifier matching `fbmcp-c`'s place list (for example `dubai/marsa-dubai`) so `daph` can correlate owner properties with market analytics in `fbmcp-c`.
- **Channex (optional)**: When `Channex:ApiKey` is configured, `fbmcp-crud-real-estate` pushes availability and nightly prices to Channex over HTTPS, pulls booking revisions and Airbnb guest requests, and optionally receives announcements at `POST /api/v1/channel-events`, which say which house to read. With `Channex:Reviews` it also reads guests' reviews and posts the replies that their owner approved.
- **Model servers (optional)**: `ReviewAi:SortUrl` and `ReviewAi:ReplyUrl` are OpenAI-compatible servers (`/v1/chat/completions` with a JSON schema). They get only the text of a review or a reply, never a guest's name.

### `monitoring` (`fbmcp-crud-monitoring`)

- **`daph`**: Reads incident configuration, summaries, lists, details, evidence, timelines, and administers bridge connections (`INCIDENTS_URL`).
- **`fbmcp-c`**: When auto-incidents are enabled in `fbmcp-c`, its alerting subsystem calls `http://fbmcp-crud-monitoring:5130` (`POST /api/v1/incidents`) with `alertFingerprint` and `autoCreated: true` to create or deduplicate open incidents.
- **External ITSM systems (optional)**:
  - **Jira Cloud / Data Center**: Outbound REST v3 calls for issue creation, status transitions, comments, and status polling; inbound HMAC-signed webhooks at `POST /api/v1/incidents/bridges/{bridgeId}/webhook`.
  - **Generic Webhooks**: Outbound HMAC-SHA256 signed JSON events (`bridge.test`, `incident.created`, `incident.updated`, `incident.commented`) and inbound HMAC-signed status/comment updates.

### `hotels` and `schools`

- **`hotels`**: Standalone vertical API backed by `fbmcp_crud_hotels` storing per-owner hotel properties, room counts, monthly KPI budgets/targets, and calendar/comp-set events.
- **`schools`**: Standalone vertical host backed by `fbmcp_crud_schools` wired to `Fbmcp.Crud.Hosting` for health checks, OpenAPI, and `/api/v1` authentication.

## Network Boundaries (`fbmcp-docker`)

In `fbmcp-docker/docker-compose.yml`, the deployed CRUD services span three Docker networks:

- **`edge`** (`172.30.80.0/24`): Exposes `fbmcp-crud-real-estate` and `fbmcp-crud-monitoring` to Caddy (`proxy`) and browser traffic from `daph`.
- **`app`**: Internal service-to-service communication (`fbmcp-houses-mcp` -> `fbmcp-crud-real-estate`, `fbmcp-c` -> `fbmcp-crud-monitoring`).
- **`data`** (`internal: true`): Isolated database network connecting `fbmcp-crud-real-estate`, `fbmcp-crud-monitoring`, `fbmcp-crud-db`, and `fbmcp-crud-monitoring-db` to PostgreSQL 17 (`postgres:5432`).
