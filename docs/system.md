# The fbmcp system, seen from fbmcp-crud

The whole system, with every repository and every flow, is described in daph's
[system architecture](../../daph/docs/system.md). This page shows where fbmcp-crud fits in it.

| Repository        | Job                                                                           |
| ----------------- | ----------------------------------------------------------------------------- |
| fbme, fbmp, fbmdr | Native libraries: extract, parse, report.                                     |
| fbmcp-w           | The agent. Runs workflows and talks to fbmcp-c.                               |
| fbmcp-c           | The server: agents, ingest, rows and summaries, and the portal's API.         |
| fbmcp-a           | Keycloak: token checks, token exchange, users and roles.                      |
| **fbmcp-crud**    | **This repository.** CRUD APIs per vertical: the records people keep by hand. |
| daph              | The portal.                                                                   |
| fbmcp-ai          | fbmcp-assist, fbmcp-query, fbmcp-admin and the local MCP servers.             |
| fbmcp-l           | License keys and issuing.                                                     |
| fbmcp-docker      | Runs everything, Keycloak included.                                           |

## How fbmcp-crud connects

```mermaid
flowchart LR
  daph["daph"] -- "sign-in (OIDC + PKCE)" --> kc["Keycloak"]
  daph -- "/api/v1 (user token,<br/>audience fbmcp-crud)" --> crud["fbmcp-crud"]
  crud -- "token checks" --> a["fbmcp-a"]
  a --> kc
  daph -- "market figures" --> c["fbmcp-c"]
  crud <-- "free nights, prices<br/>and bookings" --> cx["Channex"]
```

- fbmcp-c holds what agents ingest; fbmcp-crud holds what people type in. They never call each other.
- fbmcp-crud calls one service outside: Channex, which passes free nights and prices to Airbnb and Booking.com, and
  brings their bookings back. Only when it has a key, and only for the houses their owners put on the platforms.
- daph joins them on the page: it asks fbmcp-c what homes in the same area, of the same type and size went for. That question
  never says whose house it is.
