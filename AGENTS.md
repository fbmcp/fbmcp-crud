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
6. **Preserve OpenAPI snapshots.** Do not delete committed OpenAPI JSON snapshots (`real-estate/docs/api/real-estate.openapi.json`, `monitoring/docs/api/monitoring.openapi.json`). Update them when API contracts change.
7. **No documents in code comments.** Never name, link to, or cite a documentation file (`*.md`) in a code comment, docstring, or configuration-file comment. Write the reason in the comment itself. When you edit a comment that names one, remove the reference. Files the program reads or packages at run time are not documentation files.

## Repository Layout

- `Directory.Build.props` — Shared .NET 10 settings (`net10.0`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `Version=4.0.0`, `AspNetPatch=10.0.15`, `FbmcpARoot=../fbmcp-a`).
- `global.json` — Pins .NET SDK `10.0.100` (`rollForward: latestFeature`).
- `shared/Fbmcp.Crud.Hosting/` — Shared ASP.NET Core hosting, auth wiring, validation (`Checks`), rate limiting, CORS, health checks, and OpenAPI setup.
- `real-estate/` — `Fbmcp.Crud.RealEstate.slnx` (`Api`, `Data`, `Tests`, `docs/api/real-estate.openapi.json`).
- `monitoring/` — `Fbmcp.Crud.Monitoring.slnx` (`Api`, `Data`, `Tests`, `docs/api/monitoring.openapi.json`).
- `hotels/` — `Fbmcp.Crud.Hotels.slnx` (`Api`, `Data`, `Tests`).
- `schools/` — `Fbmcp.Crud.Schools.slnx` (`Api`, `Data`, `Tests`).
- `.github/` — Release pipeline (`workflows/release.yml`), its tests and packages (`workflows/ci.yml`), and the pinned `fbmcp-a` tag (`dependencies.env`).

## Format and Lint

- Run `scripts/lint.sh --fix` after every change; `scripts/lint.sh` must pass. The release pipeline runs it as the `lint` job, and `.githooks/pre-commit` runs it before a commit in clones where `git config core.hooksPath .githooks` is set.
- The same `scripts/lint.sh` is used in every repository of the suite, with fixed tool versions. It skips vendored and generated files.

## Build, Test, and Migration Commands

```bash
# Build all vertical solutions
dotnet build real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet build monitoring/Fbmcp.Crud.Monitoring.slnx
dotnet build hotels/Fbmcp.Crud.Hotels.slnx
dotnet build schools/Fbmcp.Crud.Schools.slnx

# Run tests (set FBMCP_CRUD_TEST_POSTGRES if PostgreSQL is not on default localhost)
dotnet test monitoring/Fbmcp.Crud.Monitoring.slnx
dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx
dotnet test hotels/Fbmcp.Crud.Hotels.slnx
dotnet test schools/Fbmcp.Crud.Schools.slnx

# Refresh real-estate OpenAPI snapshot
FBMCP_CRUD_UPDATE_OPENAPI=1 dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx --filter The_OpenAPI_document_has_named_operations_and_string_enums

# Add an EF Core migration (example for real-estate)
dotnet ef migrations add <MigrationName> \
  --project real-estate/src/Fbmcp.Crud.RealEstate.Data \
  --startup-project real-estate/src/Fbmcp.Crud.RealEstate.Api
```

## Coding Conventions

- All compiler warnings are treated as errors (`TreatWarningsAsErrors=true`).
- Every vertical uses `UseNpgsql(...).UseSnakeCaseNamingConvention()` with a `DesignTimeFactory` in its `*.Data` project.
- Public HTTP endpoints live under `/api/v1` via `app.UseCrudHostingAsync<TContext>()`, except anonymous signed webhooks mapped directly on `WebApplication`.
- Validate request payloads with `Fbmcp.Crud.Hosting.Checks` (or `Results.ValidationProblem` in `hotels`) and return `404 Not Found` for records owned by another user in owner-scoped APIs.
