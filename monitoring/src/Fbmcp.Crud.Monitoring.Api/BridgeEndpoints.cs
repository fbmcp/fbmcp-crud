// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Auth;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Monitoring.Api.Bridges;
using Fbmcp.Crud.Monitoring.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Monitoring.Api;

internal static class BridgeEndpoints
{
    public static void Map(RouteGroupBuilder api, WebApplication app)
    {
        RouteGroupBuilder g = api.MapGroup("/incidents/bridges")
            .WithTags("Bridges");

        g.MapGet("", List).WithName("listBridges");
        g.MapPost("", Create).WithName("createBridge");
        g.MapPut("/{bridgeId:guid}", Update).WithName("updateBridge");
        g.MapDelete("/{bridgeId:guid}", Delete).WithName("deleteBridge");
        g.MapPost("/{bridgeId:guid}/test", Test).WithName("testBridge");

        // Inbound webhooks from external systems (Jira, ServiceNow, PagerDuty, custom) are signed via HMAC secret.
        app.MapPost("/api/v1/incidents/bridges/{bridgeId:guid}/webhook", IngestWebhook)
            .AllowAnonymous()
            .WorksAcrossUsers()
            .ExcludeFromDescription();
    }

    /// <summary>Where Jira and others reach the webhooks. Requests come through the gateway, so they do not know it.</summary>
    private static string? PublicUrl(IConfiguration config) => config["Incidents:PublicUrl"] is { Length: > 0 } url ? url : null;

    private static async Task<Ok<List<BridgeConnectionDto>>> List(
        IConfiguration config,
        MonitoringDbContext db,
        CancellationToken ct)
    {
        List<BridgeConnection> rows = await db.Bridges.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct).ConfigureAwait(false);
        return TypedResults.Ok(rows.Select(b => b.ToDto(PublicUrl(config))).ToList());
    }

    private static async Task<Results<Created<BridgeConnectionDto>, ValidationProblem>> Create(
        BridgeConnectionInput body,
        IConfiguration config,
        MonitoringDbContext db,
        SecretProtector protector,
        TimeProvider time,
        CancellationToken ct)
    {
        Checks checks = Validate(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        DateTimeOffset now = time.GetUtcNow();
        BridgeConnection entity = new()
        {
            Id = Guid.CreateVersion7(),
            CreatedAt = now,
        };
        Apply(entity, body, protector, now);
        db.Bridges.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TypedResults.Created($"/api/v1/incidents/bridges/{entity.Id:D}", entity.ToDto(PublicUrl(config)));
    }

    private static async Task<Results<Ok<BridgeConnectionDto>, NotFound, ValidationProblem>> Update(
        Guid bridgeId,
        BridgeConnectionInput body,
        IConfiguration config,
        MonitoringDbContext db,
        SecretProtector protector,
        TimeProvider time,
        CancellationToken ct)
    {
        Checks checks = Validate(body);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        BridgeConnection? entity = await db.Bridges.FirstOrDefaultAsync(b => b.Id == bridgeId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return TypedResults.NotFound();
        }
        Apply(entity, body, protector, time.GetUtcNow());
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TypedResults.Ok(entity.ToDto(PublicUrl(config)));
    }

    private static async Task<Results<NoContent, NotFound>> Delete(Guid bridgeId, MonitoringDbContext db, CancellationToken ct)
    {
        BridgeConnection? entity = await db.Bridges.FirstOrDefaultAsync(b => b.Id == bridgeId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return TypedResults.NotFound();
        }
        db.Bridges.Remove(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<BridgeTestResultDto>, NotFound>> Test(
        Guid bridgeId,
        MonitoringDbContext db,
        BridgeRegistry registry,
        SecretProtector protector,
        CancellationToken ct)
    {
        BridgeConnection? entity = await db.Bridges.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bridgeId, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return TypedResults.NotFound();
        }
        IIncidentBridge? adapter = registry.Resolve(entity.Provider);
        if (adapter is null)
        {
            return TypedResults.Ok(new BridgeTestResultDto(false, $"No adapter implemented for {entity.Provider} yet.", [], []));
        }
        string? secret = protector.Unprotect(entity.EncryptedSecret);
        try
        {
            BridgeTestResultDto res = await adapter.TestConnectionAsync(entity, secret, ct).ConfigureAwait(false);
            return TypedResults.Ok(res);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            return TypedResults.Ok(new BridgeTestResultDto(false, ex.Message, [], []));
        }
    }

    private static async Task<IResult> IngestWebhook(
        Guid bridgeId,
        HttpRequest req,
        BridgeSyncService sync,
        CancellationToken ct)
    {
        using StreamReader reader = new(req.Body);
        string body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        bool accepted = await sync.HandleWebhookAsync(bridgeId, req.Headers, body, ct).ConfigureAwait(false);
        return accepted ? TypedResults.Ok() : TypedResults.Unauthorized();
    }

    private static Checks Validate(BridgeConnectionInput body) =>
        new Checks()
            .Required("name", body.Name, 120)
            .Defined("provider", body.Provider)
            .Required("baseUrl", body.BaseUrl, 500)
            .That(Uri.TryCreate(body.BaseUrl, UriKind.Absolute, out Uri? uri) && (uri.Scheme == "https" || uri.Scheme == "http"), "baseUrl", "Must be an http or https URL.")
            .Required("authType", body.AuthType, 64)
            .Defined("syncDirection", body.SyncDirection)
            .Range("pollingIntervalSeconds", body.PollingIntervalSeconds, 30, 86_400);

    private static void Apply(BridgeConnection entity, BridgeConnectionInput body, SecretProtector protector, DateTimeOffset now)
    {
        entity.Name = body.Name.Trim();
        entity.Provider = body.Provider;
        entity.WorkspaceSlug = string.IsNullOrWhiteSpace(body.WorkspaceSlug) ? null : body.WorkspaceSlug.Trim();
        entity.BaseUrl = body.BaseUrl.Trim().TrimEnd('/');
        entity.AuthType = body.AuthType.Trim();
        entity.Username = string.IsNullOrWhiteSpace(body.Username) ? null : body.Username.Trim();
        if (!string.IsNullOrWhiteSpace(body.Secret))
        {
            entity.EncryptedSecret = protector.Protect(body.Secret.Trim());
        }
        entity.ProjectKey = string.IsNullOrWhiteSpace(body.ProjectKey) ? null : body.ProjectKey.Trim();
        entity.IssueType = string.IsNullOrWhiteSpace(body.IssueType) ? null : body.IssueType.Trim();
        entity.SyncDirection = body.SyncDirection;
        entity.PollingIntervalSeconds = body.PollingIntervalSeconds;
        entity.Enabled = body.Enabled;
        entity.StatusMapJson = Mapping.SerializeJson(body.StatusMap ?? []);
        entity.SeverityMapJson = Mapping.SerializeJson(body.SeverityMap ?? []);
        entity.UpdatedAt = now;
    }
}
