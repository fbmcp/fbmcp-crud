# Documentation Index

Map of all documentation files in `fbmcp-crud`.

## Root Documents

- [README.md](./README.md) — Repository overview, list of verticals, prerequisites, and build/test commands.
- [AGENTS.md](./AGENTS.md) — Mandatory rules for agents modifying code or documentation in this repository.

## Architecture

- [docs/architecture.md](./docs/architecture.md) — The shared libraries, the layers of the real-estate services, per-vertical project layout, PostgreSQL/EF Core conventions, authentication, secret protection, background workers, and releases.
- [docs/system-architecture.md](./docs/system-architecture.md) — How `fbmcp-crud` fits into `fbmcp-suite`, including ports, databases, network boundaries, auth flow with `fbmcp-a`, and consumers (`daph`, `fbmcp-c`, `fbmcp-houses-mcp`, `fbmcp-messages`).

## Features

- [docs/features/shared-hosting.md](./docs/features/shared-hosting.md) — The shared libraries `Hosting`, `Core`, and `Ai`: JSON conventions, `Checks` validation, outcomes, language models, who may call, per-user rate limiting, health checks, OpenAPI, and startup migrations.
- [docs/features/real-estate-api.md](./docs/features/real-estate-api.md) — Real-estate CRUD endpoints, calendar locking, rent tracking, recurring maintenance with ledger syncing, and portfolio/ROI summaries.
- [docs/features/real-estate-team.md](./docs/features/real-estate-team.md) — People who own a house together, support access, and people who help an owner: coordinators and cleaners, invitations, codes of doors and lockers, cleanings, and notices.
- [docs/features/real-estate-channex.md](./docs/features/real-estate-channex.md) — Channex channel manager integration for real-estate: availability/price pushing, booking ingestion, account onboarding, guest requests, and webhook wakeups.
- [docs/features/real-estate-reviews.md](./docs/features/real-estate-reviews.md) — Guests' reviews for real-estate: reading them, sorting and counting subjects, dangers, suggested replies, and posting an approved reply.
- [docs/features/real-estate-messages.md](./docs/features/real-estate-messages.md) — Guests' messages for real-estate: how conversations at Channex are noted and passed to `fbmcp-messages`, and how an owner's answer goes out.
- [docs/features/real-estate-conversations.md](./docs/features/real-estate-conversations.md) — The service `fbmcp-messages`: keeping conversations, sending an answer once, suggested answers, its API and its settings.
- [docs/features/real-estate-own-data.md](./docs/features/real-estate-own-data.md) — The copy of an owner's data, a guest's copy and deletion, keeping periods, and what happens when an account is deleted.
- [docs/features/monitoring-incidents.md](./docs/features/monitoring-incidents.md) — Monitoring incident management API: workspace configuration, incident CRUD with optimistic concurrency, alert fingerprint deduplication, evidence, timelines, and MTTA/MTTR summaries.
- [docs/features/monitoring-bridges.md](./docs/features/monitoring-bridges.md) — Monitoring ITSM bridge subsystem: `BridgeConnection` management, Data Protection credential encryption, transactional outbox worker, Jira REST v3 adapter, and signed HMAC webhook adapter.
- [docs/features/hotels-api.md](./docs/features/hotels-api.md) — Hotels API endpoints and data model for properties, monthly KPI budgets, and calendar/comp-set events.
- [docs/features/schools-api.md](./docs/features/schools-api.md) — Schools API host configuration, `SchoolsDbContext`, and shared hosting endpoints.
