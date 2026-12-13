// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Fbmcp.Auth;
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

/// <summary>What the OpenAPI document of one CRUD API says about itself.</summary>
public sealed record CrudApiInfo(string Title, string Description);

/// <summary>
/// The parts every fbmcp-crud API shares: portal sign-in through fbmcp-a, CORS for daph, a per-user rate limit,
/// health checks, one OpenAPI document and enums as kebab-case strings (docs/architecture.md).
/// </summary>
public static class CrudHost
{
    /// <summary>The OpenAPI document's name: served at <c>/openapi/crud.json</c>.</summary>
    public const string DocumentName = "crud";

    public const string PortalCors = "portal";
    public const string RateLimitPolicy = "portal-user";

    /// <summary>The JSON settings of every answer: camelCase names, kebab-case enums, numbers only as numbers.</summary>
    public static void ConfigureJson(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.NumberHandling = JsonNumberHandling.Strict;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
    }

    /// <summary>Registers the shared services. <typeparamref name="TContext"/> is the API's database.</summary>
    public static IServiceCollection AddCrudHosting<TContext>(this IServiceCollection s, IConfiguration config, CrudApiInfo info)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(info);
        s.TryAddSingleton(TimeProvider.System);
        s.AddProblemDetails();
        s.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));

        // Portal users: tokens checked by fbmcp-a. The audience is fbmcp-crud (Auth:Audience).
        s.AddFbmcpAuth(config);

        // daph on another origin: only /api/v1 allows it.
        string[] origins = config.GetSection("Cors:Origins").Get<string[]>() ?? [];
        s.AddCors(o => o.AddPolicy(PortalCors, p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()
            .WithExposedHeaders("Location")));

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

        s.AddOpenApi(DocumentName, o => o.AddDocumentTransformer((doc, _, _) =>
        {
            doc.Info = new OpenApiInfo { Title = info.Title, Version = "1.0.0", Description = info.Description };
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
    /// Migrates the database when <c>Database:MigrateOnStartup</c> is true, adds the middleware, maps the health
    /// checks and the OpenAPI document, and returns the <c>/api/v1</c> group: signed-in users only, any role.
    /// </summary>
    public static async Task<RouteGroupBuilder> UseCrudHostingAsync<TContext>(this WebApplication app)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
        {
            await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TContext>().Database.MigrateAsync().ConfigureAwait(false);
        }

        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        // After authorization, so the limit is per signed-in user.
        app.UseRateLimiter();

        // The API's shape is not public: any signed-in portal user may read it.
        app.MapOpenApi("/openapi/{documentName}.json").RequireAuthorization(AuthPolicies.Viewer);
        app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
        app.MapHealthChecks("/health/ready");

        return app.MapGroup("/api/v1")
            .RequireCors(PortalCors)
            .RequireAuthorization(AuthPolicies.Viewer)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }

    /// <summary>The signed-in user's id: their Keycloak subject. Every owned row carries it.</summary>
    public static string OwnerId(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        string id = principal.User().UserId;
        return id.Length > 0 ? id : throw new InvalidOperationException("A checked request has no subject.");
    }
}

/// <summary>Ready only while the database answers.</summary>
internal sealed class DatabaseHealthCheck<TContext>(TContext db) : IHealthCheck
    where TContext : DbContext
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The database cannot be reached.");
}
