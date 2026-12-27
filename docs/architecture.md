# Internal Architecture

`fbmcp-crud` is a multi-vertical .NET 10 repository where each domain vertical is an independent ASP.NET Core Minimal API and Entity Framework Core data layer built on top of one shared hosting library (`Fbmcp.Crud.Hosting`).

## Repository & Build Structure

- `global.json` pins SDK `10.0.100` (`rollForward: latestFeature`).
- `Directory.Build.props` applies common build settings to every project:
  - `TargetFramework=net10.0`, `LangVersion=latest`, `Nullable=enable`, `ImplicitUsings=enable`
  - `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `Deterministic=true`
  - `Version=4.0.0`, `AspNetPatch=10.0.15`
  - `FbmcpARoot` defaults to `$(MSBuildThisFileDirectory)../fbmcp-a` so `Fbmcp.Crud.Hosting` can reference `$(FbmcpARoot)/src/Fbmcp.Auth.Client/Fbmcp.Auth.Client.csproj`.
- Each vertical has its own `.slnx` solution referencing `shared/Fbmcp.Crud.Hosting`, its `*.Api` project, its `*.Data` project, and its `*.Tests` project:
  - `real-estate/Fbmcp.Crud.RealEstate.slnx`
  - `monitoring/Fbmcp.Crud.Monitoring.slnx`
  - `hotels/Fbmcp.Crud.Hotels.slnx`
  - `schools/Fbmcp.Crud.Schools.slnx`

Each `*.Api` project loads `appsettings.json` plus an optional `appsettings.Local.json` (`reloadOnChange: false`) and exposes `public partial class Program;` for `WebApplicationFactory<Program>` in tests.

## Shared Hosting (`Fbmcp.Crud.Hosting`)

`shared/Fbmcp.Crud.Hosting/CrudHost.cs` and `Checks.cs` centralize cross-cutting concerns across all verticals:

1. **JSON Serialization (`CrudHost.ConfigureJson`)**:
   - Uses `JsonNumberHandling.Strict` (numbers are not accepted as JSON strings).
   - Registers `JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)` so enums serialize as kebab-case strings unless overridden by `[JsonStringEnumMemberName]`.
2. **Authentication (`Fbmcp.Auth.Client`)**:
   - `AddFbmcpAuth(config)` registers bearer authentication delegating token introspection to `fbmcp-a`.
   - Configured via `Auth:ServiceUrl`, `Auth:ServiceSecret`, and `Auth:Audience` (default `fbmcp-crud`).
   - `ClaimsPrincipal.OwnerId()` extracts `principal.User().UserId` (Keycloak subject) and throws `InvalidOperationException` if empty.
3. **CORS (`PortalCors = "portal"`)**:
   - Reads allowed origins from `Cors:Origins` (`string[]`).
   - Allows any header and any method, and exposes the `Location` response header.
   - Applied only to the `/api/v1` route group.
4. **Rate Limiting (`RateLimitPolicy = "portal-user"`)**:
   - Fixed-window limiter configured by `RateLimit:ApiPerMinute` (default `600`, minimum `1`), window `1 minute`, `QueueLimit = 0`.
   - Partitioned by `AuthClaims.Subject`, falling back to `RemoteIpAddress`, then `"anonymous"`.
   - Runs after `UseAuthentication()` and `UseAuthorization()` so limits apply per signed-in user.
   - Returns HTTP `429 Too Many Requests` with `Retry-After: 60`.
5. **Health Checks**:
   - `/health/live` — liveness probe (`Predicate = _ => false`, no dependency checks).
   - `/health/ready` — readiness probe running `DatabaseHealthCheck<TContext>` (`db.Database.CanConnectAsync`).
6. **OpenAPI (`DocumentName = "crud"`)**:
   - Mapped at `/openapi/{documentName}.json` (`/openapi/crud.json`) and protected by `AuthPolicies.Viewer`.
   - Declares HTTP bearer security scheme (`bearer`).
7. **Base Route Group (`/api/v1`)**:
   - `UseCrudHostingAsync<TContext>()` returns a `RouteGroupBuilder` for `/api/v1` with `RequireCors(PortalCors)`, `RequireAuthorization(AuthPolicies.Viewer)`, `RequireRateLimiting(RateLimitPolicy)`, and problem responses for `401` and `403`.
8. **Validation (`Checks`)**:
   - Accumulates field-level errors (`Required`, `MaxLength`, `Range`, `Defined`, `That`, `Add`) and converts them to `TypedResults.ValidationProblem` (`400 Bad Request`, `application/problem+json`).

## Persistence, Migrations, and Concurrency

All verticals use PostgreSQL via `Npgsql.EntityFrameworkCore.PostgreSQL` (`10.0.4`) and `EFCore.NamingConventions` (`10.0.1`):

- **Naming**: Every `DbContext` calls `.UseNpgsql(connectionString).UseSnakeCaseNamingConvention()`.
- **Primary keys**: Entities created by the APIs use `Guid.CreateVersion7()` for time-ordered UUIDs (except `ChannelChange` which uses `long`, `ChannelProgress` which has one row, `ChannelBudget` which uses `Name`, `NightPrice` which uses composite `(HouseId, Night)`, `ChannelLink` which uses `HouseId`, `ChannelOwner` which uses `OwnerId`, `ChannelAccount` which uses `(HouseId, ExternalId)`, `ChannelRequest` and `Review` which use Channex's string `Id`, and `ReviewMention` which uses `(ReviewId, Topic, Good)`).
- **Startup migrations**: Controlled by `Database:MigrateOnStartup` (default `false`). When `true`, `UseCrudHostingAsync<TContext>()` executes `Database.MigrateAsync()` before serving requests.
- **Design-time migrations**: Every `*.Data` project includes a `DesignTimeFactory : IDesignTimeDbContextFactory<TContext>` so `dotnet ef migrations add` runs without connecting to a live database.
- **Concurrency control**:
  - `real-estate` uses PostgreSQL row-level locking (`SELECT 1 FROM houses WHERE id = {houseId} FOR NO KEY UPDATE` in `HouseCalendar.LockCalendar`) inside explicit transactions to serialize booking/tenancy/price/channel updates per house. It also uses PostgreSQL advisory locks (`pg_try_advisory_lock` in `ChannelLock`, so one running copy at a time reads bookings, accounts or requests, or queues the daily repeat, and `pg_advisory_xact_lock(hashtextextended(owner, 0))` for Channex owner group creation).
  - `monitoring` uses optimistic concurrency on `Incident.Version` (`IsConcurrencyToken()`), returning `409 Conflict` when a `PATCH` supplies a stale version.

## Tenancy and Authorization Models

The verticals use two distinct scoping models:

- **Per-owner isolation (`real-estate`, `hotels`)**: Every root record (`House`, `HotelProperty`) stores `OwnerId = user.OwnerId()`. All queries filter by `OwnerId`, and requests targeting another user's resource ID return `404 Not Found` rather than `403 Forbidden`. Any signed-in user (`AuthPolicies.Viewer`) can manage their own records.
- **Role-based workspace access (`monitoring`)**: Incidents are scoped by `WorkspaceSlug`, and endpoints enforce `Fbmcp.Auth` role policies:
  - `AuthPolicies.Viewer`: read config, summary, incident list, incident detail.
  - `AuthPolicies.Operator`: create/update incidents, add comments, add/delete evidence, trigger manual bridge sync.
  - `AuthPolicies.Admin`: update incident config, delete incidents, manage and test bridges.

## Encryption, Secrets, and Webhooks

- **`monitoring` bridge credentials**: `Program.cs` registers ASP.NET Core Data Protection with application name `"fbmcp-crud-monitoring"` and optionally persists keys to `Incidents:KeysDir` (`PersistKeysToFileSystem`). `SecretProtector` wraps a dedicated protector (`"fbmcp-crud.monitoring.bridge-secrets.v1"`) to encrypt `BridgeConnection.EncryptedSecret` at rest.
- **`monitoring` inbound webhooks**: `POST /api/v1/incidents/bridges/{bridgeId:guid}/webhook` is mapped directly on `WebApplication` with `.AllowAnonymous().ExcludeFromDescription()`. `JiraIncidentBridge` checks `X-Hub-Signature` or `X-Fbmcp-Signature`, and `WebhookIncidentBridge` checks `X-Fbmcp-Signature`, using HMAC-SHA256 (`SecretProtector.ComputeHmacSha256Hex`) and constant-time comparison (`CryptographicOperations.FixedTimeEquals`).
- **`real-estate` Channex client & webhook**:
  - `ChannexOptions.Read` requires `Channex:BaseUrl` to be `https://` and `Channex:WebhookSecret` (when set) to be at least 32 characters.
  - `ChannexClient` attaches the `user-api-key` header and disables HTTP redirects (`AllowAutoRedirect = false`) so the API key is never forwarded to another host.
  - When both `Channex:ApiKey` and `Channex:WebhookSecret` are set, `POST /api/v1/channel-events` is mapped with `.AllowAnonymous().RequireRateLimiting(CrudHost.RateLimitPolicy).ExcludeFromDescription()`. It hashes `X-Channex-Webhook-Secret` with SHA-256 and compares it in constant time before it notes in the database which house to read.

## Background Workers

- **`monitoring` (`OutboxWorker`)**: `BackgroundService` polling `SyncOutbox` every `Incidents:OutboxPollSeconds` seconds (default `5`, minimum `1`). Processes up to 20 pending items per cycle with exponential backoff (`2^attempts * 5` seconds, max 5 attempts).
- **`real-estate` (`ChannelWorker`)**: Registered only when `Channex:ApiKey` is non-empty. Runs separate 2-second loops for reading bookings, platform accounts, guests' requests and reviews, for queuing the daily repeat, and 8 senders that each claim one house from the waiting list in the database. All calls to Channex are counted in `channel_budgets`, for every running copy together.
- **`real-estate` (`ReviewWorker`)**: Registered only when `ReviewAi:SortUrl` is set. Runs `ReviewAi:Workers` loops that each claim one review in the database, ask a model server about it without holding a connection, and save the answer only if the review still has the same text.

## OpenAPI Snapshots and Testing

- Committed OpenAPI snapshots live at `real-estate/docs/api/real-estate.openapi.json` and `monitoring/docs/api/monitoring.openapi.json`.
- `real-estate`, `hotels`, and `schools` integration tests use `WebApplicationFactory<Program>` with a per-fixture throwaway PostgreSQL database (`FBMCP_CRUD_TEST_POSTGRES`, default `Host=localhost`), `Database:MigrateOnStartup=true`, and an in-memory `TestAuthApiClient` accepting `test:{user}:{role,role}` tokens.
- `monitoring` tests (`BridgeUnitTests.cs`) run unit tests for `SecretProtector`, `JiraIncidentBridge`, and `WebhookIncidentBridge` without external dependencies.

## Releases

Pushing a tag `vX.Y.Z` starts `.github/workflows/release.yml`; branch pushes and pull requests start nothing.

1. `version` fails unless the tag equals the version in `Directory.Build.props`.
2. `ci` (`.github/workflows/ci.yml`) tests all four verticals against PostgreSQL 17 on Linux x64 and arm64. It then publishes self-contained builds of the `real-estate` and `monitoring` APIs as `fbmcp-crud-<vertical>-X.Y.Z-<platform>.tar.gz` for `linux-x64` and `linux-arm64`. Each package holds the vertical's OpenAPI snapshot and `LICENSE`. `hotels` and `schools` are tested but not packaged.
3. `publish` checks the package names, writes `fbmcp-crud-X.Y.Z-SHA256SUMS.txt`, and creates the GitHub release with every package.

`ci.yml` checks out `fbmcp-a` at the tag `FBMCP_A_REF` pinned in `.github/dependencies.env`. The optional secret `FBMCP_REPOS_TOKEN` gives access to it when that repository is private.
