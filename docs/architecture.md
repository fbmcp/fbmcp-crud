# Architecture

fbmcp-crud is one ASP.NET Core host per vertical (.NET 10), each in front of its own PostgreSQL database. The hosts
share one library, `Fbmcp.Crud.Hosting`, so they sign in, limit and describe themselves the same way.

```mermaid
flowchart LR
  daph["daph<br/>My houses"] -- "Bearer token<br/>/api/v1" --> re["real-estate API"]
  re -. "token checks<br/>audience fbmcp-crud" .-> a["fbmcp-a"]
  re --> pg1[("fbmcp_crud_real_estate")]
  re <-- "free nights and prices out,<br/>bookings in" --> cx["Channex<br/>(Airbnb, Booking.com…)"]
  ho["hotels API<br/>(skeleton)"] --> pg2[("fbmcp_crud_hotels")]
  sc["schools API<br/>(skeleton)"] --> pg3[("fbmcp_crud_schools")]
  subgraph shared["Fbmcp.Crud.Hosting"]
    h["auth, CORS, rate limit,<br/>health, OpenAPI, checks"]
  end
  re --- shared
  ho --- shared
  sc --- shared
```

## Layout of a vertical

- `src/*.Data`: the entities, the `DbContext` and the migrations. Tables and columns are snake case; enums are stored
  as text.
- `src/*.Api`: `Program.cs`, the contracts (request and response records), one endpoints class per resource, and any
  services such as the real-estate `Summaries`.
- `tests/*.Tests`: the API over a throwaway PostgreSQL database, with a fake token checker.

## Request path

1. The `/api/v1` group requires a signed-in user with at least the viewer role. fbmcp-a checks the token and its
   audience (`fbmcp-crud`).
2. Each user has a fixed-window rate limit (`RateLimit:ApiPerMinute`, default 600).
3. The endpoint checks its input with `Checks`; a bad input is a 400 problem with an `errors` map.
4. Every row has an owner, the token's `sub`. A query always filters on it, so another user's row is a 404, for admins
   too.
   The one address outside this group is real estate's `channel-events`, which Channex calls with a shared secret. It reads
   nothing and answers nothing; it only makes the worker look for bookings sooner.
5. Errors are RFC 7807 problem details. JSON enums are kebab case, and numbers are numbers only.

There is no license check: the portal checks its license, and fbmcp-crud holds the user's own records only.

## Health and OpenAPI

- `/health/live` answers when the process runs; `/health/ready` also reaches the database. Neither needs sign-in.
- `/openapi/crud.json` describes the API and needs sign-in.

## Settings

Sections: `ConnectionStrings:Database`, `Database:MigrateOnStartup`, `Auth` (fbmcp-a's URL, client and audience),
`Cors:Origins` and `RateLimit:ApiPerMinute`. Real estate also has `Channex` (`ApiKey`, `BaseUrl`, `WebhookSecret`): the
[booking platforms](../real-estate/README.md#booking-platforms). Without a key it makes no calls outside.

## Deployment

fbmcp-docker builds one image per vertical from `fbmcp-docker/fbmcp-crud/Dockerfile` (build args `VERTICAL` and
`PROJECT`). Only real estate runs today, as `fbmcp-crud-real-estate` on port 5130, behind the proxy at
`FBMCP_CRUD_URL`. Keycloak has a bearer-only client `fbmcp-crud`, and the portal client adds it to the token's
audience.

See [system.md](system.md) for the system around it.
