# System Architecture

`fbmcp-crud` provides the domain-specific CRUD APIs in Layer 3 of `fbmcp-suite`. While `fbmcp-c` stores ingested telemetry, rules, and analytics, `fbmcp-crud` stores operator-managed domain records (real-estate portfolios, monitoring incidents, hotel reference data, and school records) in dedicated PostgreSQL databases.

## Suite Topology

```mermaid
flowchart LR
    Browser["daph (Angular SPA)<br/>edge:8443"]
    Proxy["Caddy Reverse Proxy<br/>edge:80/443"]
    Auth["fbmcp-a<br/>auth:5120"]
    KC["Keycloak 26.4<br/>realms/fbmcp"]
    Core["fbmcp-c<br/>edge/app/data:5081"]
    HousesMcp["fbmcp-houses-mcp<br/>edge/app:5140"]
    Assist["fbmcp-assist<br/>edge/app:5100"]
    Msg["fbmcp-messages<br/>edge/app/data:5160"]

    RE["fbmcp-crud-real-estate<br/>edge/app/data:5130"]
    MON["fbmcp-crud-monitoring<br/>edge/app/data:5130"]
    PG["PostgreSQL 17<br/>data:5432"]

    Channex["Channex API<br/>(Optional HTTPS)"]
    Models["Model servers for reviews and messages<br/>(Optional, OpenAI-compatible)"]
    ITSM["Jira / Webhook ITSM<br/>(Optional HTTP/HTTPS)"]

    Browser -->|/gateway/*| Proxy
    Proxy --> GW["fbmcp-gateway<br/>edge/app/data:5170"]
    GW --> RE
    GW --> MON
    GW --> Msg
    Proxy -->|What Channex announces| RE
    Proxy -->|Webhooks of Jira and others| MON
    Assist -->|MCP| HousesMcp
    HousesMcp -->|Token exchange| Auth
    HousesMcp -->|Bearer fbmcp-crud| RE
    Core -->|Auto-incidents| MON
    Msg -->|Certificate to read,<br/>owner's token to send| RE
    Msg --> PG
    RE -->|Invitations, notices| Acc["fbmcp-accounts<br/>auth:5180"]
    Msg -->|Suggested answers| Models
    Msg -->|Introspect bearer| Auth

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

| Service / Vertical | Port | PostgreSQL Database | Init / Migration Service |
| --- | --- | --- | --- |
| `fbmcp-crud-real-estate` | `5130` | `fbmcp_crud_real_estate` | `fbmcp-crud-db`, `fbmcp-crud-migrate` |
| `fbmcp-messages` | `5160` | `fbmcp_messages` | `fbmcp-messages-db`, `fbmcp-messages-migrate` |
| `fbmcp-crud-monitoring` | `5130` | `fbmcp_crud_monitoring` | `fbmcp-crud-monitoring-db`, `fbmcp-crud-monitoring-migrate` |
| `hotels` (`Fbmcp.Crud.Hotels.Api`) | `5130` | `fbmcp_crud_hotels` | the program with the argument `migrate` |
| `schools` (`Fbmcp.Crud.Schools.Api`) | `5130` | `fbmcp_crud_schools` | the program with the argument `migrate` |

## Authentication Flow (`fbmcp-a` and Keycloak)

All `fbmcp-crud` verticals authenticate incoming HTTP requests through `Fbmcp.Auth.Client` against `fbmcp-a` (`https://fbmcp-a:5120` in Docker):

1. Users sign in through `fbmcp-gateway`, which keeps their tokens. The browser gets none.
2. `daph` calls `/gateway/houses/`, `/gateway/incidents/` and `/gateway/messages/`. The gateway passes a call on with a token of the user for audience `fbmcp-crud`.
3. `fbmcp-houses-mcp` receives MCP tokens (`fbmcp-mcp` audience) from `fbmcp-assist` and uses RFC 8693 token exchange via `fbmcp-a` to obtain tokens scoped for audience `fbmcp-crud` before calling `fbmcp-crud-real-estate`.
4. Each `fbmcp-crud` API asks `fbmcp-a` at every request whether the token still counts and carries audience `fbmcp-crud` (`Auth:Audience`).
5. `fbmcp-a` returns the user subject (`UserId`), username, and Keycloak roles (`member`, `viewer`, `operator`, `admin`). `Fbmcp.Auth` turns them into permissions, and `Fbmcp.Crud.Hosting` checks the permission of each call.

Every service is known by its certificate, and each path names who may call it ([features/shared-hosting.md](./features/shared-hosting.md)).

## Consumers and External Integrations

### `real-estate` (`fbmcp-crud-real-estate`)

- **`daph`**: Calls `/api/v1/houses`, bookings, tenancies, prices, maintenance, ledger, facts, calendar, portfolio summaries, channel endpoints, and those for owners together, support, and the people who help an owner. `daph` generates its TypeScript client from `real-estate/docs/api/real-estate.openapi.json`.
- **`fbmcp-houses-mcp`** (`fbmcp-ai/domains/real-estate/mcp/fbmcp-houses-mcp`, port `5140`): Read-only MCP server used by `fbmcp-assist` to query a user's houses, stays, and summaries from `fbmcp-crud-real-estate`.
- **`fbmcp-messages`** (`real-estate/messages`, port `5160`, optional): Keeps the conversations with guests. It reads them, and what the owner wrote about the house for that guest, through `/internal/v1/message-threads` with its certificate, and sends an owner's answer through `/api/v1/message-threads` with that owner's token.
- **`fbmcp-accounts`** (optional): Sends the invitations and the emails to cleaners (`Accounts:Url`), and leads the deletion of accounts. `fbmcp-a` says which email address a user has confirmed, and makes an invited person an owner when they save their first house.
- **`fbmcp-c` market data link**: `House.PlaceId` stores a place identifier matching `fbmcp-c`'s place list (for example `dubai/marsa-dubai`) so `daph` can correlate owner properties with market analytics in `fbmcp-c`.
- **Channex (optional)**: When `Channex:ApiKey` is configured, `fbmcp-crud-real-estate` pushes availability and nightly prices to Channex over HTTPS, pulls booking revisions and Airbnb guest requests, and receives announcements at `POST /api/v1/channel-events`, which say which house to read. Channex must be able to reach that address from the internet; without announcements news is read only at the start, on request, before nights open, and once a day. With `Channex:Reviews` it also reads guests' reviews and posts the replies that their owner approved.
- **Model servers (optional)**: `ReviewAi:SortUrl` and `ReviewAi:ReplyUrl` are OpenAI-compatible servers (`/v1/chat/completions` with a JSON schema). They get only the text of a review or a reply, never a guest's name.

### `monitoring` (`fbmcp-crud-monitoring`)

- **`daph`**: Reads incident configuration, summaries, lists, details, evidence, timelines, and administers bridge connections.
- **`fbmcp-c`**: When auto-incidents are enabled in `fbmcp-c`, its alerting subsystem calls `https://fbmcp-crud-monitoring:5130` (`POST /internal/v1/incidents`) with its certificate, with `alertFingerprint` and `autoCreated: true` to create or deduplicate open incidents.
- **External ITSM systems (optional)**:
  - **Jira Cloud / Data Center**: Outbound REST v3 calls for issue creation, status transitions, comments, and status polling; inbound HMAC-signed webhooks at `POST /api/v1/incidents/bridges/{bridgeId}/webhook`.
  - **Generic Webhooks**: Outbound HMAC-SHA256 signed JSON events (`bridge.test`, `incident.created`, `incident.updated`, `incident.commented`) and inbound HMAC-signed status/comment updates.

### `hotels` and `schools`

- **`hotels`**: Standalone vertical API backed by `fbmcp_crud_hotels` storing per-owner hotel properties, room counts, monthly KPI budgets/targets, and calendar/comp-set events.
- **`schools`**: Standalone vertical host backed by `fbmcp_crud_schools` wired to `Fbmcp.Crud.Hosting` for health checks, OpenAPI, and `/api/v1` authentication.

## Key Service

`fbmcp-crud-real-estate` and `fbmcp-messages` read and make the keys of their owners in the key service (OpenBao) of `fbmcp-docker`, over TLS 1.3 and each with its own account. Neither starts without the settings `Keys:*`. The other verticals do not use it. What is encrypted is in [architecture.md](./architecture.md).

## Network Boundaries (`fbmcp-docker`)

In `fbmcp-docker/docker-compose.yml`, the deployed CRUD services span three Docker networks:

- **`edge`** (`172.30.80.0/24`): Exposes `fbmcp-crud-real-estate` and `fbmcp-crud-monitoring` to Caddy (`proxy`) and browser traffic from `daph`.
- **`app`**: Internal service-to-service communication (`fbmcp-houses-mcp` and `fbmcp-messages` -> `fbmcp-crud-real-estate`, `fbmcp-c` -> `fbmcp-crud-monitoring`).
- **`data`** (`internal: true`): Isolated database network connecting `fbmcp-crud-real-estate`, `fbmcp-crud-monitoring`, `fbmcp-crud-db`, and `fbmcp-crud-monitoring-db` to PostgreSQL 17 (`postgres:5432`).
