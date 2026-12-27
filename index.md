# Documentation Index

Map of all documentation files in `fbmcp-crud`.

## Root Documents

- [README.md](./README.md) — Repository overview, list of verticals, prerequisites, and build/test commands.
- [AGENTS.md](./AGENTS.md) — Mandatory rules for agents modifying code or documentation in this repository.

## Architecture

- [docs/architecture.md](./docs/architecture.md) — Internal architecture of `Fbmcp.Crud.Hosting`, per-vertical project layout, PostgreSQL/EF Core conventions, authentication, secret protection, background workers, and releases.
- [docs/system-architecture.md](./docs/system-architecture.md) — How `fbmcp-crud` fits into `fbmcp-suite`, including ports, databases, network boundaries, auth flow with `fbmcp-a`, and consumers (`daph`, `fbmcp-c`, `fbmcp-houses-mcp`).

## Features

- [docs/features/shared-hosting.md](./docs/features/shared-hosting.md) — Shared `Fbmcp.Crud.Hosting` library: JSON conventions, `Checks` validation, CORS, per-user rate limiting, health checks, OpenAPI, and startup migrations.
- [docs/features/real-estate-api.md](./docs/features/real-estate-api.md) — Real-estate CRUD endpoints, calendar locking, rent tracking, recurring maintenance with ledger syncing, and portfolio/ROI summaries.
- [docs/features/real-estate-channex.md](./docs/features/real-estate-channex.md) — Channex channel manager integration for real-estate: availability/price pushing, booking ingestion, account onboarding, guest requests, and webhook wakeups.
- [docs/features/real-estate-reviews.md](./docs/features/real-estate-reviews.md) — Guests' reviews for real-estate: reading them, sorting and counting subjects, dangers, suggested replies, and posting an approved reply.
- [docs/features/monitoring-incidents.md](./docs/features/monitoring-incidents.md) — Monitoring incident management API: workspace configuration, incident CRUD with optimistic concurrency, alert fingerprint deduplication, evidence, timelines, and MTTA/MTTR summaries.
- [docs/features/monitoring-bridges.md](./docs/features/monitoring-bridges.md) — Monitoring ITSM bridge subsystem: `BridgeConnection` management, Data Protection credential encryption, transactional outbox worker, Jira REST v3 adapter, and signed HMAC webhook adapter.
- [docs/features/hotels-api.md](./docs/features/hotels-api.md) — Hotels API endpoints and data model for properties, monthly KPI budgets, and calendar/comp-set events.
- [docs/features/schools-api.md](./docs/features/schools-api.md) — Schools API host configuration, `SchoolsDbContext`, and shared hosting endpoints.
