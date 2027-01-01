# Shared Hosting (`Fbmcp.Crud.Hosting`)

`shared/Fbmcp.Crud.Hosting` is a class library referenced by every API (`real-estate`, `fbmcp-messages`, `monitoring`, `hotels`, `schools`). It provides consistent HTTP pipeline setup, authentication, callers, rate limiting, health checks, JSON serialization, OpenAPI generation, and turning what a use case answers into HTTP. It builds on `shared/Fbmcp.Crud.Core`, which knows nothing of HTTP.

## Public API

### `CrudApiInfo`

`public sealed record CrudApiInfo(string Title, string Description, string Document = "crud", bool ListsServer = true)`

Supplies the title and description embedded in the OpenAPI document (`Version = "1.0.0"`), its name, and whether it names the address it was asked at.

### `CrudHost`

Constants:
- `DocumentName = "crud"` (the usual document name, served at `/openapi/crud.json`)
- `RateLimitPolicy = "portal-user"`

Properties:
- `Json`: the `JsonSerializerOptions` of every answer, for calls between services.

Methods:
- `ConfigureJson(JsonSerializerOptions options)`:
  - Sets `NumberHandling = JsonNumberHandling.Strict`.
  - Adds `JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)`.
- `AddCrudHosting<TContext>(this IServiceCollection s, IConfiguration config, CrudApiInfo info)`:
  - Registers `TimeProvider.System` (via `TryAddSingleton`), ProblemDetails, HTTP JSON options, and `AddFbmcpAuth(config)`.
  - Registers fixed-window rate limiting policy `"portal-user"` using `RateLimit:ApiPerMinute` (default `600`, minimum `1`, 1-minute window, `QueueLimit = 0`). Partitions by `AuthClaims.Subject`, then `RemoteIpAddress`, then `"anonymous"`. Rejected requests receive HTTP `429` with `Retry-After: 60`.
  - Registers `DatabaseHealthCheck<TContext>` under the name `"database"`.
  - Registers the OpenAPI document `CrudApiInfo.Document` with HTTP `bearer` security scheme and global security requirement.
- `AddServiceIdentity()` (`Fbmcp.Auth.Identity`) opens the service with its certificate.
- `UseCrudHostingAsync(this WebApplication app, calls, others)`:
  - Lets only named services in (`UseServiceCallers`): `fbmcp-gateway` on `/api/v1` and `/openapi`, the same container on `/health`, and those that `others` adds. Real estate adds `fbmcp-houses-mcp`, `fbmcp-messages`, and the proxy for what Channex announces. Monitoring adds the proxy for webhooks and `fbmcp-c` for alerts.
  - Checks both database accounts and the row rules (`CheckDatabaseAsync`), and stops the start when they are not right.
  - Configures middleware in order: `UseExceptionHandler()`, `UseStatusCodePages()`, `UseAuthentication()`, `UseAuthorization()`, `UseRateLimiter()`.
  - Maps:
    - `GET /openapi/{documentName}.json` (requires `records.use`)
    - `GET /health/live` (`Predicate = _ => false`, always healthy while process runs)
    - `GET /health/ready` (runs `DatabaseHealthCheck<TContext>`, executes `CanConnectAsync`)
  - Returns a `RouteGroupBuilder` for `/api/v1` with `RequirePermissions(calls)`, `RequireRateLimiting(RateLimitPolicy)`, and OpenAPI problem metadata for `401` and `403`.
- `Caller(this ClaimsPrincipal principal)`:
  - Returns a `Caller` with `principal.User().UserId` (Keycloak subject). Throws `InvalidOperationException` if empty.

### `Answers`

Extensions that turn an `Outcome<T>` into the typed results of a route: `Ok()`, `Created(address)`, and `NoContent()`. A failure becomes `400`, `404`, `409`, or `503`. A failure that the route does not declare throws, so the OpenAPI document never leaves out an answer.

## `Fbmcp.Crud.Core`

- `Caller(string Id)`: who asks.
- `IOwned` and `OwnedBy(owner)`: the records of one owner. `OwnedBy(owner, together)` and `OwnedByAny(owners)` add the ids of houses that the user owns with others. This is the only place that compares an owner.
- `Outcome<T>`: a value, or why there is none (`Invalid`, `Missing`, `Refused`, `Unavailable`).

### `Checks`

Fluent field-level validator (`shared/Fbmcp.Crud.Core/Checks.cs`). `Answers` turns it into `ValidationProblem` (`400 Bad Request`, `application/problem+json` with `errors` map):
- `Ok` (`bool`)
- `Required(field, value, maxLength)` — rejects null/whitespace or length > `maxLength`
- `MaxLength(field, value, maxLength)`
- `Range(field, decimal? value, min, max)` and `Range(field, int? value, min, max)`
- `Defined<TEnum>(field, TEnum value)` — validates `Enum.IsDefined(value)`
- `That(bool ok, field, message)`
- `Add(field, message)`
- `Errors` — the messages of each field
- `Problem()` (in `Answers`) — returns `TypedResults.ValidationProblem(...)`

## `Fbmcp.Crud.Ai`

`ILanguageModel.AskAsync(Question)` asks one question and returns JSON in the shape that was asked for. `ModelDownException` means that nobody would get an answer now; `ModelAnswerException` means that this one question got none that can be used. The prompts, the settings, and the checks of an answer stay with the service that asks.

- `LocalModel` asks a server with the OpenAI chat API, such as `llama-server`. Reviews and drafted messages use it.
- `CloudModel` asks Claude through the Anthropic SDK. Its address comes from the constructor and never from an environment variable. An answer counts only when the model ended it by itself. It needs an `IBudget`: tokens are set aside before each question and settled after it, and without them nothing is asked. No service registers it and no setting turns it on.
- `InstallationBudget` is the budget of the installation that `fbmcp-c` keeps (`/internal/v1/assistant-usage`). When it is used up, or cannot be asked, it throws `ModelDownException`, so the work waits.

## AI Choice (`AiChoices`)

`MapAiChoice<TContext>` adds `GET` and `PUT /api/v1/ai/{what}`: whether language models work with what guests write, `off` or `local`, for the whole installation. Both need `ai.manage`. The choice is one row in the service's own table `ai_choice`, `local` at first. The workers read it before each piece of work, so a change counts in every running copy without a restart. The answer also says whether the installation has a model for it (`ready`).

## Shared Configuration Keys

| Key | Default | Purpose |
| --- | --- | --- |
| `ConnectionStrings:Database` | per-vertical | The database, with the account for signed-in users |
| `ConnectionStrings:Worker` | per-vertical | The same database, with the account for background work |
| `ConnectionStrings:Migrations` | — | Only for the argument `migrate`: the same database, with the account that owns the tables |
| `Database:UserAccount`, `Database:WorkerAccount` | per-vertical | Only for the argument `migrate`: the names of the two other accounts |
| `Auth:ServiceUrl` | `https://localhost:5120` | `fbmcp-a` base URL |
| `Service:Certificates` | `""` | The folder with the service's certificate. Required |
| `Service:Port`, `Service:LocalPort` | per-vertical | The port for other services, and the one for its own container |
| `Auth:Audience` | `fbmcp-crud` | Required JWT audience |
| `RateLimit:ApiPerMinute` | `600` | Fixed-window requests per minute per user |
