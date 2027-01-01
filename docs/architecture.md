# Internal Architecture

`fbmcp-crud` is a multi-vertical .NET 10 repository where each domain vertical is an independent ASP.NET Core Minimal API and Entity Framework Core data layer built on top of shared libraries (`shared/`).

## Repository & Build Structure

- `global.json` pins SDK `10.0.100` (`rollForward: latestFeature`).
- `Directory.Build.props` applies common build settings to every project:
  - `TargetFramework=net10.0`, `LangVersion=latest`, `Nullable=enable`, `ImplicitUsings=enable`
  - `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `Deterministic=true`
  - `Version=4.1.0`, `AspNetPatch=10.0.15`
  - `FbmcpARoot` defaults to `$(MSBuildThisFileDirectory)../fbmcp-a` so `Fbmcp.Crud.Hosting` can reference `$(FbmcpARoot)/src/Fbmcp.Auth.Client/Fbmcp.Auth.Client.csproj`.
- Each vertical has its own `.slnx` solution referencing the shared libraries, its `*.Api` project, its `*.Data` project, and its `*.Tests` project:
  - `real-estate/Fbmcp.Crud.RealEstate.slnx`, which also holds `fbmcp-messages` (`real-estate/messages/`), a service with its own process and database
  - `monitoring/Fbmcp.Crud.Monitoring.slnx`
  - `hotels/Fbmcp.Crud.Hotels.slnx`
  - `schools/Fbmcp.Crud.Schools.slnx`

Each `*.Api` project loads `appsettings.json` plus an optional `appsettings.Local.json` (`reloadOnChange: false`) and exposes `public partial class Program;` for `WebApplicationFactory<Program>` in tests.

## Shared Libraries (`shared/`)

| Library | Holds | Knows of |
| --- | --- | --- |
| `Fbmcp.Crud.Core` | `Caller`, `IOwned`, `OwnedBy`, `Outcome<T>`, `Checks` | nothing else |
| `Fbmcp.Crud.Hosting` | the HTTP pipeline, and `Answers`, which turns an `Outcome<T>` into an HTTP answer | `Core`, ASP.NET Core, `Fbmcp.Auth.Client` |
| `Fbmcp.Crud.Ai` | `ILanguageModel` with a local and a cloud version, and the budget a cloud model needs | the Anthropic SDK |

## Layers of the Real-Estate Services

```mermaid
flowchart LR
    R["*Endpoints.cs<br/>routes"] --> U["*Service.cs<br/>use cases"]
    U --> A["HouseAccess<br/>who may do what"]
    A --> O["Ownership.OwnedBy<br/>the owner rule"]
    U --> D[("DbContext")]
    A --> D
    W["Background workers"] --> D
```

- The API has one folder per feature (`Houses`, `Bookings`, `Tenancies`, `People`, `Prices`, `Maintenance`, `Ledger`, `Facts`, `Portfolio`, `Channels`, `Messages`, `Reviews`, `Team`, `Codes`, `Cleanings`, `Assigned`), each with its routes, its use cases, and its contracts.
- A route reads the request, calls one use case with the `Caller`, and turns the `Outcome<T>` into an answer: `Invalid` is `400`, `Missing` is `404`, `Refused` is `409`, `Unavailable` is `503`.
- `HouseAccess` is the one place that decides which houses a caller may do a `HouseAction` with. Every action needs an owner, and deleting or sharing a house the one who manages it. The use cases reach whatever belongs to a house through the houses that it returns.
- `TeamAccess` is the same for people who help an owner. The use cases of the folder `Assigned` ask it, and use `TeamDbContext`, which always works with the team's database account ([features/real-estate-team.md](./features/real-estate-team.md)).
- `Fbmcp.Messages` compares only the owner of a conversation, through `OwnedBy`, and passes the owner's own token on to the real-estate API (`IOwnerToken`), which checks it again.
- Background workers and `MessageRelay` act for the system, not for a user. `MessageRelay` answers only `fbmcp-messages`, known by its certificate, and only reads what guests wrote.
- `ArchitectureTests` reads the source and fails when a layer reaches past the next one. `SeparateOwnersTests` makes every call of the API as another owner.

## Shared Hosting (`Fbmcp.Crud.Hosting`)

`shared/Fbmcp.Crud.Hosting/CrudHost.cs` and `Fbmcp.Crud.Core/Checks.cs` centralize cross-cutting concerns across all verticals:

1. **JSON Serialization (`CrudHost.ConfigureJson`)**:
   - Uses `JsonNumberHandling.Strict` (numbers are not accepted as JSON strings).
   - Registers `JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)` so enums serialize as kebab-case strings unless overridden by `[JsonStringEnumMemberName]`.
2. **Authentication (`Fbmcp.Auth.Client`)**:
   - `AddFbmcpAuth(config)` registers bearer authentication delegating token introspection to `fbmcp-a`.
   - Configured via `Auth:ServiceUrl` and `Auth:Audience` (default `fbmcp-crud`).
   - `ClaimsPrincipal.Caller()` makes the `Caller` from `principal.User().UserId` (Keycloak subject) and throws `InvalidOperationException` if empty.
3. **Callers (`Fbmcp.Auth.Identity`)**:
   - A service answers only with TLS and to services of the same installation, known by their certificates.
   - `/api/v1` and `/openapi` are for `fbmcp-gateway`. An API names further callers itself.
4. **Rate Limiting (`RateLimitPolicy = "portal-user"`)**:
   - Fixed-window limiter configured by `RateLimit:ApiPerMinute` (default `600`, minimum `1`), window `1 minute`, `QueueLimit = 0`.
   - Partitioned by `AuthClaims.Subject`, falling back to `RemoteIpAddress`, then `"anonymous"`.
   - Runs after `UseAuthentication()` and `UseAuthorization()` so limits apply per signed-in user.
   - Returns HTTP `429 Too Many Requests` with `Retry-After: 60`.
5. **Health Checks**:
   - `/health/live` — liveness probe (`Predicate = _ => false`, no dependency checks).
   - `/health/ready` — readiness probe running `DatabaseHealthCheck<TContext>` (`db.Database.CanConnectAsync`).
6. **OpenAPI**:
   - Mapped at `/openapi/{documentName}.json` (`/openapi/crud.json`, and `/openapi/messages.json` for `fbmcp-messages`) and protected by the permission `records.use`.
   - Declares HTTP bearer security scheme (`bearer`).
7. **Base Route Group (`/api/v1`)**:
   - `UseCrudHostingAsync<TContext>(calls)` returns a `RouteGroupBuilder` for `/api/v1` with `RequirePermissions(calls)`, `RequireRateLimiting(RateLimitPolicy)`, and problem responses for `401` and `403`.
8. **Validation (`Checks`)**:
   - Accumulates field-level errors (`Required`, `MaxLength`, `Range`, `Defined`, `That`, `Add`) and converts them to `TypedResults.ValidationProblem` (`400 Bad Request`, `application/problem+json`).

## Persistence, Migrations, and Concurrency

All verticals use PostgreSQL via `Npgsql.EntityFrameworkCore.PostgreSQL` (`10.0.4`) and `EFCore.NamingConventions` (`10.0.1`):

- **Naming**: Every `DbContext` calls `.UseNpgsql(connectionString).UseSnakeCaseNamingConvention()`.
- **Primary keys**: Entities created by the APIs use `Guid.CreateVersion7()` for time-ordered UUIDs (except `ChannelChange` which uses `long`, `ChannelProgress` which has one row, `ChannelBudget` which uses `Name`, `NightPrice` which uses composite `(HouseId, Night)`, `ChannelLink` which uses `HouseId`, `ChannelOwner` which uses `OwnerId`, `ChannelAccount` which uses `(HouseId, ExternalId)`, `ChannelRequest` and `Review` which use Channex's string `Id`, and `ReviewMention` which uses `(ReviewId, Topic, Good)`).
- **Accounts**: Every service signs in with two accounts, one for signed-in users and one for background work. The real-estate API has a third for requests of people who help an owner. None owns a table.
- **Setup step**: Started with the only argument `migrate`, each program applies its migrations and row rules as the owner of the tables, and ends (`CrudHost`, `Fbmcp.Auth.Database`). Without that step for its own version a service does not start.
- **Design-time migrations**: Every `*.Data` project includes a `DesignTimeFactory : IDesignTimeDbContextFactory<TContext>` so `dotnet ef migrations add` runs without connecting to a live database.
- **Concurrency control**:
  - `real-estate` uses PostgreSQL row-level locking (`SELECT 1 FROM houses WHERE id = {houseId} FOR NO KEY UPDATE` in `HouseCalendar.LockCalendar`) inside explicit transactions to serialize booking/tenancy/price/channel updates per house. It also uses PostgreSQL advisory locks (`pg_try_advisory_lock` in `ChannelLock`, so one running copy at a time reads bookings, accounts or requests, or queues the daily repeat, and `pg_advisory_xact_lock(hashtextextended(owner, 0))` for Channex owner group creation). `People.LockPeople` takes `pg_advisory_xact_lock(hashtextextended(owner, 1))`, so that two saves at once do not make one guest two people.
  - `monitoring` uses optimistic concurrency on `Incident.Version` (`IsConcurrencyToken()`), returning `409 Conflict` when a `PATCH` supplies a stale version.

## Tenancy and Authorization Models

The verticals use two distinct scoping models:

- **Per-owner isolation (`real-estate`, `hotels`)**: Every root record (`House`, `HotelProperty`) stores the `OwnerId` of the caller who made it. All queries go through `Ownership.OwnedBy`, and requests targeting another user's resource ID return `404 Not Found` rather than `403 Forbidden`. Every user with a role (`records.use`) can manage their own records.
- **Role-based workspace access (`monitoring`)**: Incidents are scoped by `WorkspaceSlug`, and each call asks for a permission of `Fbmcp.Auth`:
  - `operations.read` (every role): read config, summary, incident list, incident detail.
  - `operations.manage` (operators and admins): create/update incidents, add comments, add/delete evidence, trigger manual bridge sync.
  - `alerting.manage` (admins): update incident config, delete incidents, manage and test bridges.

Each API lists the permission of every `/api/v1` call by operation id in `Calls.ByOperation`. A call that is missing there is refused to everyone.

### Row rules in the database

`OwnedBy` in the code and row rules in PostgreSQL protect the same rows twice. Each service lists all its tables in `DatabaseRules.cs`, and the setup step fails when one is missing.

- In `real-estate` and `fbmcp-messages` every table with records of a user has an `owner_id`. For the records of a house, triggers fill it in from the house, and a second foreign key keeps it equal to the house's owner.
- A signed-in user's request gets only the rows whose `owner_id` is that user, whatever the query asks for. In `real-estate` and `fbmcp-messages` that can also be the id of a group of owners that the user is one of. It cannot change an `owner_id`; only the function `give_houses` does, for houses that the user manages.
- Requests that belong to no user (webhooks, which check a secret, and `/internal`, which checks the certificate of the caller) and the background workers use the workers' account. `ArchitectureTests.Only_these_work_for_all_owners` lists the files that do.
- A request of somebody who helps an owner uses the team's account. It sees only the rows of the houses where that user helps, and only the columns of their role.
- `monitoring` has no rows of single users, so its rules only limit what each account may do with a table. `hotels` and `schools`, which `fbmcp-docker` does not install, have accounts and rights of the same kind; `hotels` has a row rule only for its properties.

## Encryption, Secrets, and Webhooks

- **Personal details in `real-estate` and `fbmcp-messages`**: Names, contacts, notes, door codes and other facts, reviews and messages are properties of type `Sealed` (`Fbmcp.Auth.Database`). The database holds them only encrypted, with one key per owner from the key service (`Keys:Url`, `Keys:Account`), which knows each service by its certificate. The two services have accounts and keys of their own. `migrate` encrypts what is still readable, and each column refuses readable text.
  - Amounts, dates, a house's name and address, review topics and scores, booking codes and external ids stay readable, because the database searches, sorts and adds them. `EncryptionTests` lists every readable text column with its reason, and fails for a new one.
  - `person_marks` hold fingerprints of the name, phone and email. They are different for every owner.
  - Sharing a house with another owner encrypts all its texts anew with the key of the group (`HouseSharing`).
  - Without the key service, a request about an owner whose key was not used in the last 12 hours answers `503`. Bookings from platforms are read later.
- **`monitoring` bridge credentials**: `Program.cs` registers ASP.NET Core Data Protection with application name `"fbmcp-crud-monitoring"` and optionally persists keys to `Incidents:KeysDir` (`PersistKeysToFileSystem`). `SecretProtector` wraps a dedicated protector (`"fbmcp-crud.monitoring.bridge-secrets.v1"`) to encrypt `BridgeConnection.EncryptedSecret` at rest.
- **`monitoring` inbound webhooks**: `POST /api/v1/incidents/bridges/{bridgeId:guid}/webhook` is mapped directly on `WebApplication` with `.AllowAnonymous().ExcludeFromDescription()`. `JiraIncidentBridge` checks `X-Hub-Signature` or `X-Fbmcp-Signature`, and `WebhookIncidentBridge` checks `X-Fbmcp-Signature`, using HMAC-SHA256 (`SecretProtector.ComputeHmacSha256Hex`) and constant-time comparison (`CryptographicOperations.FixedTimeEquals`).
- **`real-estate` Channex client & webhook**:
  - `ChannexOptions.Read` requires `Channex:BaseUrl` to be `https://` and `Channex:WebhookSecret` (when set) to be at least 32 characters.
  - `ChannexClient` attaches the `user-api-key` header and disables HTTP redirects (`AllowAutoRedirect = false`) so the API key is never forwarded to another host.
  - When both `Channex:ApiKey` and `Channex:WebhookSecret` are set, `POST /api/v1/channel-events` is mapped with `.AllowAnonymous().ExcludeFromDescription()` and no rate limit, because Channex may not repeat an announcement refused with `429`. It hashes `X-Channex-Webhook-Secret` with SHA-256 and compares it in constant time before it notes in the database which house to read.
  - `/internal/v1/message-threads` answers only the certificate of `fbmcp-messages`. It only reads. Sending needs the owner's own token.

## Background Workers

- **`monitoring` (`OutboxWorker`)**: `BackgroundService` polling `SyncOutbox` every `Incidents:OutboxPollSeconds` seconds (default `5`, minimum `1`). Processes up to 20 pending items per cycle with exponential backoff (`2^attempts * 5` seconds, max 5 attempts).
- **`real-estate` (`ChannelWorker`)**: Registered only when `Channex:ApiKey` is non-empty. Sleeps until the next due time in the database or until a request changes something (`ChannelSchedule`, `ChannelWake`). Then it runs separate loops for reading bookings, platform accounts, guests' requests, reviews and conversations, for queuing the daily repeat, and 8 senders that each claim one house from the waiting list in the database. All calls to Channex are counted in `channel_budgets`, for every running copy together.
- **`real-estate` (`TeamWorker`)**: Compares the cleanings of a house with its stays when a database trigger noted the house, sends cleaners their emails, makes what follows from a task that a coordinator finished, and reminds of the cleanings of the next day from 18:00 at the house. Several copies can run at once.
- **`real-estate` (`ReviewWorker`)**: Registered only when `ReviewAi:SortUrl` is set. Works only while the admins' choice is not `off`. Runs one loop for each address in `ReviewAi:SortUrl` and `ReviewAi:ReplyUrl`. Each claims one review in the database, asks its server about it without holding a connection, and saves the answer only if the review still has the same text.

## OpenAPI Snapshots and Testing

- Committed OpenAPI snapshots live at `real-estate/docs/api/real-estate.openapi.json`, `real-estate/messages/docs/api/messages.openapi.json` and `monitoring/docs/api/monitoring.openapi.json`.
- `real-estate`, `hotels`, and `schools` integration tests use `WebApplicationFactory<Program>` with a per-fixture throwaway PostgreSQL database (`FBMCP_CRUD_TEST_POSTGRES`, default `Host=localhost`), accounts of its own, and an in-memory `TestAuthApiClient` accepting `test:{user}:{role,role}` tokens.
- `monitoring` tests (`BridgeUnitTests.cs`) run unit tests for `SecretProtector`, `JiraIncidentBridge`, and `WebhookIncidentBridge` without external dependencies.

## Releases

Pushing a tag `vX.Y.Z` starts `.github/workflows/release.yml`; branch pushes and pull requests start nothing.

1. `version` fails unless the tag equals the version in `Directory.Build.props`.
2. `ci` (`.github/workflows/ci.yml`) tests all four verticals against PostgreSQL 17 on Linux x64 and arm64. It then publishes self-contained builds of the `real-estate` and `monitoring` APIs as `fbmcp-crud-<vertical>-X.Y.Z-<platform>.tar.gz` and of `fbmcp-messages` as `fbmcp-messages-X.Y.Z-<platform>.tar.gz` for `linux-x64` and `linux-arm64`. Each package holds its OpenAPI snapshot and `LICENSE`. `hotels` and `schools` are tested but not packaged.
3. `publish` checks the package names, writes `fbmcp-crud-X.Y.Z-SHA256SUMS.txt`, and creates the GitHub release with every package.

`ci.yml` checks out `fbmcp-a` at the tag `FBMCP_A_REF` pinned in `.github/dependencies.env`. The optional secret `FBMCP_REPOS_TOKEN` gives access to it when that repository is private.
