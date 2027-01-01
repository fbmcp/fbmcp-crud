// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using System.Text.Json.Serialization;
using Fbmcp.Auth;
using Fbmcp.Crud.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Hosting;

/// <param name="Ready">This installation has a model for it. Without one nothing is read, whatever is chosen.</param>
/// <param name="UpdatedBy">The admin who changed it last; null: nobody did.</param>
public sealed record AiChoiceDto(AiMode Mode, bool Ready, string? UpdatedBy, DateTimeOffset? UpdatedAt);

public sealed record AiChoiceInput([property: JsonRequired] AiMode Mode);

/// <summary>The admins' choice, kept in the database, so that every running copy of the service follows it.</summary>
public sealed class AiChoices<TContext>(TContext db, TimeProvider time)
    where TContext : DbContext
{
    /// <summary>Asked before each piece of work, so a change counts at once and without a restart.</summary>
    public async Task<bool> IsOnAsync(CancellationToken ct) => (await ReadAsync(ct)).Mode != AiMode.Off;

    public async Task<AiChoice> ReadAsync(CancellationToken ct) =>
        await db.Set<AiChoice>().AsNoTracking().SingleAsync(c => c.Id == AiChoice.OnlyId, ct);

    public async Task SaveAsync(AiMode mode, string by, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        await db.Set<AiChoice>().Where(c => c.Id == AiChoice.OnlyId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Mode, mode).SetProperty(c => c.UpdatedBy, by).SetProperty(c => c.UpdatedAt, now), ct);
    }
}

/// <summary>The routes of the choice. Each service gives them names of its own, and only admins the permission.</summary>
public static class AiChoiceEndpoints
{
    /// <param name="what">What the models read: the last part of the address.</param>
    /// <param name="ready">Whether the service has a model for it.</param>
    public static void MapAiChoice<TContext>(this RouteGroupBuilder api, string what, string readName, string saveName, Func<IServiceProvider, bool> ready)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder g = api.MapGroup("/ai/" + what).WithTags("AI");
        g.MapGet("", async (AiChoices<TContext> choices, HttpContext http, CancellationToken ct) =>
            TypedResults.Ok(Dto(await choices.ReadAsync(ct), ready(http.RequestServices)))).WithName(readName);
        g.MapPut("", async Task<Results<Ok<AiChoiceDto>, ValidationProblem>> (
            AiChoiceInput body, AiChoices<TContext> choices, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            var checks = new Checks();
            if (!checks.That(Enum.IsDefined(body.Mode), "mode", "One of: off, local.").Ok)
            {
                return checks.Problem();
            }
            await choices.SaveAsync(body.Mode, user.User().UserName, ct);
            return TypedResults.Ok(Dto(await choices.ReadAsync(ct), ready(http.RequestServices)));
        }).WithName(saveName);
    }

    private static AiChoiceDto Dto(AiChoice c, bool ready) => new(c.Mode, ready, c.UpdatedBy, c.UpdatedAt);
}
