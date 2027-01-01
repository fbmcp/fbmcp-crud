# Schools API

`schools/` (`Fbmcp.Crud.Schools.Api`, `Fbmcp.Crud.Schools.Data`, and `Fbmcp.Crud.Schools.Tests`) provides the ASP.NET Core host, EF Core context, and test harness wired to `Fbmcp.Crud.Hosting`.

## Implemented Components

- **Host (`Program.cs`)**:
  - Loads `appsettings.json` and optional `appsettings.Local.json`.
  - Registers `SchoolsDbContext` with `UseNpgsql(ConnectionStrings:Database).UseSnakeCaseNamingConvention()`.
  - Calls `AddCrudHosting<SchoolsDbContext>` with OpenAPI title `"fbmcp-crud schools API"`.
  - Calls `UseCrudHostingAsync<SchoolsDbContext>()`, which checks the database accounts, maps the `/api/v1` authenticated route group, and exposes the shared endpoints.
- **Database (`SchoolsDbContext`)**:
  - Empty `DbContext` with initial EF Core migration (`20261213104726_Initial`) and `DesignTimeFactory` targeting `Host=localhost;Database=fbmcp_crud_schools`.
- **Exposed Endpoints**:
  - `GET /health/live` — Liveness probe (anonymous).
  - `GET /health/ready` — Readiness probe checking PostgreSQL connectivity via `SchoolsDbContext` (anonymous).
  - `GET /openapi/crud.json` — OpenAPI document (requires the permission `records.use`).
- **Tests (`Fbmcp.Crud.Schools.Tests`)**:
  - `ApiFactory` provisions a temporary PostgreSQL database (`fbmcp_crud_schools_test_<id>`), runs the setup step in it, and injects `TestAuthApiClient`.
  - `SkeletonTests` verifies host startup, health checks, authentication, and OpenAPI endpoint behavior.
