// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Fbmcp.Crud.Core;
using Fbmcp.Auth;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi;

namespace Fbmcp.Crud.Hosting;

/// <summary>What the OpenAPI document of one API says about itself.</summary>
/// <param name="Document">Its name: it is served at <c>/openapi/{name}.json</c>.</param>
/// <param name="ListsServer">It names the address it was asked at.</param>
public sealed record CrudApiInfo(string Title, string Description, string Document = CrudHost.DocumentName, bool ListsServer = true);

/// <summary>
/// The parts every fbmcp-crud API shares: portal sign-in through fbmcp-a, which services may call it, a per-user rate limit,
/// health checks, one OpenAPI document and enums as kebab-case strings.
/// </summary>
public static class CrudHost
{
    /// <summary>The usual name of the OpenAPI document: served at <c>/openapi/crud.json</c>.</summary>
    public const string DocumentName = "crud";

    public const string RateLimitPolicy = "portal-user";

    /// <summary>How the services write JSON to each other: the same as in every answer.</summary>
    public static JsonSerializerOptions Json { get; } = NewJson();

    private static JsonSerializerOptions NewJson()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ConfigureJson(o);
        return o;
    }

    /// <summary>The JSON settings of every answer: camelCase names, kebab-case enums, numbers only as numbers.</summary>
    public static void ConfigureJson(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.NumberHandling = JsonNumberHandling.Strict;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
    }

    /// <summary>The setup step of an API: brings its tables up to date, encrypts what has to be, and sets who may do what with them.</summary>
    /// <param name="beforeSealing">Runs before the first encryption of a column, while its texts are still readable.</param>
    public static Task SetUpDatabaseAsync<TContext>(
        IConfiguration config, RowRules rules, Func<DbContextOptions<TContext>, TContext> create, Func<TContext, RowSealer, Task>? beforeSealing = null)
        where TContext : DbContext => DatabaseSetup.RunAsync(config, rules, UsePostgres, create, beforeSealing);

    private static void UsePostgres(DbContextOptionsBuilder options, string connection) => options.UseNpgsql(connection).UseSnakeCaseNamingConvention();

    /// <summary>
    /// Registers the shared services. <typeparamref name="TContext"/> is the API's database, and <paramref name="rules"/>
    /// say who may do what with its tables.
    /// </summary>
    /// <param name="seals">The database holds personal details, which are encrypted.</param>
    public static IServiceCollection AddCrudHosting<TContext>(this IServiceCollection s, IConfiguration config, RowRules rules, CrudApiInfo info, bool seals = false)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(info);
        if (seals)
        {
            s.AddSealing(config);
            s.AddSingleton(new SealingCheck(app => app.CheckSealingAsync<TContext>()));
        }
        s.AddFbmcpDatabase<TContext>(config, rules, UsePostgres);
        s.TryAddSingleton(TimeProvider.System);
        s.AddScoped<AiChoices<TContext>>();
        s.AddProblemDetails();
        s.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));

        // Portal users: tokens checked by fbmcp-a. The audience is fbmcp-crud (Auth:Audience).
        s.AddFbmcpAuth(config);

        int perMinute = Math.Max(1, config.GetValue("RateLimit:ApiPerMinute", 600));
        s.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (ctx, _) =>
            {
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                return ValueTask.CompletedTask;
            };
            o.AddPolicy(RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                http.User.FindFirstValue(AuthClaims.Subject) ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        s.AddHealthChecks().AddCheck<DatabaseHealthCheck<TContext>>("database");

        s.AddOpenApi(info.Document, o => o.AddDocumentTransformer((doc, _, _) =>
        {
            doc.Info = new OpenApiInfo { Title = info.Title, Version = "1.0.0", Description = info.Description };
            if (!info.ListsServer)
            {
                doc.Servers = [];
            }
            doc.AddComponent<IOpenApiSecurityScheme>("bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "A Keycloak access token for the fbmcp-crud audience; fbmcp-a checks it and its roles.",
            });
            doc.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("bearer", doc)] = [] }];
            return Task.CompletedTask;
        }));
        return s;
    }

    /// <summary>
    /// Registers the same database once more, with the account for people who help an owner: <typeparamref name="TContext"/>
    /// has only what they may see.
    /// </summary>
    public static IServiceCollection AddCrudTeam<TContext>(this IServiceCollection s, IConfiguration config)
        where TContext : DbContext, ITeamDatabase => s.AddTeamDatabase<TContext>(config, UsePostgres);

    /// <summary>
    /// Checks that the row rules hold for the database's accounts and that nothing personal would be stored readable, adds the middleware, maps the health checks and the
    /// OpenAPI document, and returns the <c>/api/v1</c> group. <paramref name="calls"/> names the permission of each call by
    /// its operation id; a call that is not in it is refused to everyone. The portal comes through the gateway;
    /// <paramref name="others"/> adds the services that call this one, each with its paths.
    /// </summary>
    public static async Task<RouteGroupBuilder> UseCrudHostingAsync(
        this WebApplication app, IReadOnlyDictionary<string, string> calls, Action<ServiceCallers>? others = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ServiceCallers callers = new ServiceCallers().AllowLocal("/health").Allow("/api/v1", ServiceNames.Gateway).Allow("/openapi", ServiceNames.Gateway);
        others?.Invoke(callers);
        app.UseServiceCallers(callers);
        await app.CheckDatabaseAsync().ConfigureAwait(false);
        if (app.Services.GetService<SealingCheck>() is { } sealing)
        {
            await sealing.Run(app).ConfigureAwait(false);
        }

        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthWithDatabase();
        // After authorization, so the limit is per signed-in user.
        app.UseRateLimiter();

        // The API's shape is not public: only users with a role may read it.
        app.MapOpenApi("/openapi/{documentName}.json").RequireAuthorization(Permissions.RecordsUse);
        app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
        app.MapHealthChecks("/health/ready");

        return app.MapGroup("/api/v1")
            .RequirePermissions(calls)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }

    /// <summary>The signed-in user, for the use cases.</summary>
    public static Caller Caller(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        string id = principal.User().UserId;
        return id.Length > 0 ? new Caller(id) : throw new InvalidOperationException("A checked request has no subject.");
    }
}

/// <summary>The check of a database with encrypted texts.</summary>
internal sealed record SealingCheck(Func<WebApplication, Task> Run);

/// <summary>Ready only while the database answers.</summary>
internal sealed class DatabaseHealthCheck<TContext>(TContext db) : IHealthCheck
    where TContext : DbContext
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The database cannot be reached.");
}
