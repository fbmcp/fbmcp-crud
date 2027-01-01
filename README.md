# fbmcp-crud

`fbmcp-crud` is a collection of .NET 10 domain CRUD web APIs backed by PostgreSQL and authenticated through `fbmcp-a`. All verticals share common libraries in `shared/`; the hosting library (`Fbmcp.Crud.Hosting`) configures authentication, certificates between services, per-user rate limiting, health checks, JSON serialization, and OpenAPI generation.

See [index.md](./index.md) for the complete documentation map.

## Verticals

| Vertical | Solution | Default Database | Summary |
| --- | --- | --- | --- |
| `real-estate` | `real-estate/Fbmcp.Crud.RealEstate.slnx` | `fbmcp_crud_real_estate` | Per-owner houses, bookings, tenancies, the people who stay, nightly prices, maintenance tasks, ledger entries, what guests should know, calendar, portfolio summaries, optional Channex channel sync, guests' reviews, and passing guests' messages to `fbmcp-messages`. |
| `real-estate/messages` | `real-estate/Fbmcp.Crud.RealEstate.slnx` | `fbmcp_messages` | `fbmcp-messages`, a service of its own: the conversations with guests on booking platforms, and suggested answers. |
| `monitoring` | `monitoring/Fbmcp.Crud.Monitoring.slnx` | `fbmcp_crud_monitoring` | Workspace-scoped incident management, evidence, timelines, MTTA/MTTR summaries, alert deduplication, and Jira/webhook ITSM bridges. |
| `hotels` | `hotels/Fbmcp.Crud.Hotels.slnx` | `fbmcp_crud_hotels` | Per-owner hotel properties, monthly budgets/targets, and calendar/comp-set events. |
| `schools` | `schools/Fbmcp.Crud.Schools.slnx` | `fbmcp_crud_schools` | Minimal CRUD host wired to `Fbmcp.Crud.Hosting` and `SchoolsDbContext`. |

## Prerequisites

- .NET SDK `10.0.100` (pinned in `global.json` with `rollForward: latestFeature`)
- PostgreSQL (used by all APIs at runtime and by integration tests)
- A local checkout of `fbmcp-a` at `../fbmcp-a` (or pass `-p:FbmcpARoot=/path/to/fbmcp-a` when building)

## Build and Test

Build each vertical solution independently:

```bash
dotnet build real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet build monitoring/Fbmcp.Crud.Monitoring.slnx
dotnet build hotels/Fbmcp.Crud.Hotels.slnx
dotnet build schools/Fbmcp.Crud.Schools.slnx
```

Run tests:

```bash
# Monitoring unit tests (in-memory, no PostgreSQL required)
dotnet test monitoring/Fbmcp.Crud.Monitoring.slnx

# Integration tests (create and drop temporary databases on PostgreSQL)
# Optional: set FBMCP_CRUD_TEST_POSTGRES="Host=localhost;Username=postgres;Password=..."
# Real estate also needs the key service (Docker)
eval "$(../fbmcp-docker/fbmcp-docker/scripts/test-key-service.sh start)"
dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet test hotels/Fbmcp.Crud.Hotels.slnx
dotnet test schools/Fbmcp.Crud.Schools.slnx
```

To regenerate the committed OpenAPI snapshots of the real-estate API (`real-estate/docs/api/`) and of `fbmcp-messages` (`real-estate/messages/docs/api/`):

```bash
FBMCP_CRUD_UPDATE_OPENAPI=1 dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx --filter The_OpenAPI_document
```

## Format and Lint

```bash
scripts/lint.sh                        # check every source file (needs uv)
scripts/lint.sh --fix                  # fix what the tools can fix
git config core.hooksPath .githooks    # once per clone: run the check before every commit
```

## Documentation

All architecture and feature documentation lives in `docs/`. Start at [index.md](./index.md).
