# Shared Hosting (`Fbmcp.Crud.Hosting`)

`shared/Fbmcp.Crud.Hosting` is a class library referenced by every vertical API (`real-estate`, `monitoring`, `hotels`, `schools`). It provides consistent HTTP pipeline setup, authentication, rate limiting, CORS, health checks, JSON serialization, OpenAPI generation, and request validation.

## Public API

### `CrudApiInfo`

`public sealed record CrudApiInfo(string Title, string Description)`

Supplies the title and description embedded in the OpenAPI document (`Version = "1.0.0"`).

### `CrudHost`

Constants:
- `DocumentName = "crud"` (served at `/openapi/crud.json`)
- `PortalCors = "portal"`
- `RateLimitPolicy = "portal-user"`

Methods:
- `ConfigureJson(JsonSerializerOptions options)`:
  - Sets `NumberHandling = JsonNumberHandling.Strict`.
  - Adds `JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)`.
- `AddCrudHosting<TContext>(this IServiceCollection s, IConfiguration config, CrudApiInfo info)`:
  - Registers `TimeProvider.System` (via `TryAddSingleton`), ProblemDetails, HTTP JSON options, and `AddFbmcpAuth(config)`.
  - Registers CORS policy `"portal"` using `Cors:Origins` (`AllowAnyHeader()`, `AllowAnyMethod()`, `WithExposedHeaders("Location")`).
  - Registers fixed-window rate limiting policy `"portal-user"` using `RateLimit:ApiPerMinute` (default `600`, minimum `1`, 1-minute window, `QueueLimit = 0`). Partitions by `AuthClaims.Subject`, then `RemoteIpAddress`, then `"anonymous"`. Rejected requests receive HTTP `429` with `Retry-After: 60`.
  - Registers `DatabaseHealthCheck<TContext>` under the name `"database"`.
  - Registers OpenAPI document `"crud"` with HTTP `bearer` security scheme and global security requirement.
- `UseCrudHostingAsync<TContext>(this WebApplication app)`:
  - If `Database:MigrateOnStartup` is `true`, creates an async service scope and calls `Database.MigrateAsync()`.
  - Configures middleware in order: `UseExceptionHandler()`, `UseStatusCodePages()`, `UseCors()`, `UseAuthentication()`, `UseAuthorization()`, `UseRateLimiter()`.
  - Maps:
    - `GET /openapi/{documentName}.json` (requires `AuthPolicies.Viewer`)
    - `GET /health/live` (`Predicate = _ => false`, always healthy while process runs)
    - `GET /health/ready` (runs `DatabaseHealthCheck<TContext>`, executes `CanConnectAsync`)
  - Returns a `RouteGroupBuilder` for `/api/v1` with `RequireCors(PortalCors)`, `RequireAuthorization(AuthPolicies.Viewer)`, `RequireRateLimiting(RateLimitPolicy)`, and OpenAPI problem metadata for `401` and `403`.
- `OwnerId(this ClaimsPrincipal principal)`:
  - Returns `principal.User().UserId` (Keycloak subject). Throws `InvalidOperationException` if empty.

### `Checks`

Fluent field-level validator (`shared/Fbmcp.Crud.Hosting/Checks.cs`) returning `ValidationProblem` (`400 Bad Request`, `application/problem+json` with `errors` map):
- `Ok` (`bool`)
- `Required(field, value, maxLength)` — rejects null/whitespace or length > `maxLength`
- `MaxLength(field, value, maxLength)`
- `Range(field, decimal? value, min, max)` and `Range(field, int? value, min, max)`
- `Defined<TEnum>(field, TEnum value)` — validates `Enum.IsDefined(value)`
- `That(bool ok, field, message)`
- `Add(field, message)`
- `Problem()` — returns `TypedResults.ValidationProblem(...)`

## Shared Configuration Keys

| Key | Default | Purpose |
| --- | --- | --- |
| `ConnectionStrings:Database` | per-vertical | PostgreSQL connection string |
| `Database:MigrateOnStartup` | `false` | Run EF Core migrations automatically on startup |
| `Auth:ServiceUrl` | `http://localhost:5120` | `fbmcp-a` base URL |
| `Auth:ServiceSecret` | `""` | Shared service secret for `fbmcp-a` |
| `Auth:Audience` | `fbmcp-crud` | Required JWT audience |
| `Cors:Origins` | `[]` | Allowed browser origins for `/api/v1` |
| `RateLimit:ApiPerMinute` | `600` | Fixed-window requests per minute per user |
