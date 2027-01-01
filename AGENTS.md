# Agent Rules

Follow these rules whenever you read, modify, or document `fbmcp-crud`.

## Documentation Rules

1. **Code is the sole source of truth.** Derive every endpoint, field, enum value, config key, database table, and behavior directly from the source code and project files. Never invent behavior or rely on outdated comments.
2. **Document only implemented behavior.** Do not write roadmaps, speculative designs, or placeholders. Never include `TODO`, `TBD`, `FIXME`, `planned`, `future`, `coming soon`, or `left for later`.
3. **Writing style.** Use technical, simple, direct, and grounded prose. Avoid marketing language and rhetorical filler (do not use phrases such as "not only ... but also ...", "seamlessly", "leverages", or "empowers").
4. **Documentation layout.**
   - `README.md` stays flat and starter-friendly, linking directly to `index.md`.
   - `docs/architecture.md` covers internal repository architecture.
   - `docs/system-architecture.md` covers integration with `fbmcp-suite`.
   - `docs/features/<feature>.md` has one file per concrete implemented feature.
5. **Keep `index.md` synchronized.** Whenever you add, rename, or remove a markdown document, update `index.md` in the same change.
6. **Preserve OpenAPI snapshots.** Do not delete committed OpenAPI JSON snapshots (`real-estate/docs/api/real-estate.openapi.json`, `real-estate/messages/docs/api/messages.openapi.json`, `monitoring/docs/api/monitoring.openapi.json`). Update them when API contracts change.
7. **No documents in code comments.** Never name, link to, or cite a documentation file (`*.md`) in a code comment, docstring, or configuration-file comment. Write the reason in the comment itself. When you edit a comment that names one, remove the reference. Files the program reads or packages at run time are not documentation files.

## Repository Layout

- `Directory.Build.props` — Shared .NET 10 settings (`net10.0`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `Version=4.1.0`, `AspNetPatch=10.0.15`, `FbmcpARoot=../fbmcp-a`).
- `Directory.Build.targets` — Keeps a web project's own `bin` and `obj` out of its content.
- `global.json` — Pins .NET SDK `10.0.100` (`rollForward: latestFeature`).
- `shared/Fbmcp.Crud.Core/` — What use cases share: the caller and the owner rule (`Ownership.cs`), what a use case answers (`Outcome<T>`), and validation (`Checks`). It knows nothing of HTTP or of a database.
- `shared/Fbmcp.Crud.Hosting/` — Shared ASP.NET Core hosting, auth wiring, callers, rate limiting, health checks, OpenAPI setup, and turning an `Outcome<T>` into an HTTP answer (`Answers.cs`).
- `shared/Fbmcp.Crud.Ai/` — How a service asks a language model (`ILanguageModel`), used by the real-estate API and `fbmcp-messages`.
- `real-estate/` — `Fbmcp.Crud.RealEstate.slnx` (`Api`, `Data`, `Tests`, `docs/api/real-estate.openapi.json`).
- `real-estate/messages/` — `fbmcp-messages`, a service with its own process and database, in the same solution (`src/Fbmcp.Messages`, `tests/`, `docs/api/messages.openapi.json`).
- `monitoring/` — `Fbmcp.Crud.Monitoring.slnx` (`Api`, `Data`, `Tests`, `docs/api/monitoring.openapi.json`).
- `hotels/` — `Fbmcp.Crud.Hotels.slnx` (`Api`, `Data`, `Tests`).
- `schools/` — `Fbmcp.Crud.Schools.slnx` (`Api`, `Data`, `Tests`).
- `.github/` — Release pipeline (`workflows/release.yml`), its tests and packages (`workflows/ci.yml`), and the pinned `fbmcp-a` tag (`dependencies.env`).

## Format and Lint

- Run `scripts/lint.sh --fix` after every change; `scripts/lint.sh` must pass. The release pipeline runs it as the `lint` job, and `.githooks/pre-commit` runs it before a commit in clones where `git config core.hooksPath .githooks` is set.
- The same `scripts/lint.sh` is used in every repository of the suite, with fixed tool versions. It skips vendored and generated files.
- Run `scripts/scan.sh` before a release and after changing packages; it needs Docker and `uv`. It looks for secrets, packages with known weaknesses, and dangerous code. `.github/workflows/security.yml` runs it on pull requests, on `main`, every week and in the release pipeline. An exception (`.gitleaks.toml`, or a `nosemgrep` comment on the line) says why.

## Build, Test, and Migration Commands

```bash
# Build all vertical solutions
dotnet build real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet build monitoring/Fbmcp.Crud.Monitoring.slnx
dotnet build hotels/Fbmcp.Crud.Hotels.slnx
dotnet build schools/Fbmcp.Crud.Schools.slnx

# Run tests (set FBMCP_CRUD_TEST_POSTGRES if PostgreSQL is not on default localhost)
dotnet test monitoring/Fbmcp.Crud.Monitoring.slnx
# Real estate also needs the key service (Docker)
eval "$(../fbmcp-docker/fbmcp-docker/scripts/test-key-service.sh start)"
dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet test hotels/Fbmcp.Crud.Hotels.slnx
dotnet test schools/Fbmcp.Crud.Schools.slnx

# Refresh the OpenAPI snapshots of real-estate and fbmcp-messages
FBMCP_CRUD_UPDATE_OPENAPI=1 dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx --filter The_OpenAPI_document

# Add an EF Core migration (example for real-estate)
dotnet ef migrations add <MigrationName> \
  --project real-estate/src/Fbmcp.Crud.RealEstate.Data \
  --startup-project real-estate/src/Fbmcp.Crud.RealEstate.Api
dotnet ef migrations add <MigrationName> --project real-estate/messages/src/Fbmcp.Messages --output-dir Data/Migrations
```

## Coding Conventions

- All compiler warnings are treated as errors (`TreatWarningsAsErrors=true`).
- Every vertical uses `UseNpgsql(...).UseSnakeCaseNamingConvention()` with a `DesignTimeFactory` in its `*.Data` project.
- Public HTTP endpoints live under `/api/v1` via `app.UseCrudHostingAsync<TContext>()`, except anonymous signed webhooks mapped directly on `WebApplication`.
- Validate request payloads with `Fbmcp.Crud.Core.Checks` (or `Results.ValidationProblem` in `hotels`) and return `404 Not Found` for records owned by another user in owner-scoped APIs.
- Compare an owner only in `Ownership.OwnedBy`. Every entity with an `OwnerId` implements `IOwned`.
- Every table has a rule in the service's `DatabaseRules.cs`. A table with records of a user has an `owner_id` and an `Owned` rule. A `Common` rule gives each account only the rights it uses.
- Code that works for no user or for all users asks for the workers' account with `CreateWorkerScope()` or `.WorksAcrossUsers()`. `ArchitectureTests.Only_these_work_for_all_owners` lists these files with the reason.

## Layers of `real-estate/` and `fbmcp-messages`

`ArchitectureTests` checks these rules in the source and has no list of exceptions. Do not add one.

- `*Endpoints.cs` holds routes only. It reads the request, calls one use case, and turns the outcome into an answer. It does not mention a `DbContext`, `ChannexClient`, or `CrudClient`.
- `*Service.cs` holds the use cases. Each public method takes the `Caller` first and returns an `Outcome<T>`. It knows nothing of HTTP.
- `Access/HouseAccess.cs` decides which houses a caller may do a `HouseAction` with. A use case gets houses from there, never from `db.Houses`.
- A new route has to be added to `SeparateOwnersTests`, which makes every call as another owner. A route that is missing there fails the test.

## Rules for `fbmcp-messages`

- Nothing goes out to a guest without an owner's own token and the exact text that they sent. The certificate of `fbmcp-messages` alone is for reading only.
- A message is saved before it goes out and is never sent again by itself.
- Do not store what the real-estate API knows (stay, dates, person): it can change there.
