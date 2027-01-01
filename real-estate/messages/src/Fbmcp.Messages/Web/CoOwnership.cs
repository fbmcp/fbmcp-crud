// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Auth.Database;

namespace Fbmcp.Messages.Web;

/// <summary>
/// Tells the database which conversations a user shares with others: those of the houses that they own together. The houses'
/// service is asked with the user's own sign-in, and again at every request, so whoever is no owner any more sees nothing from
/// then on.
/// </summary>
internal sealed partial class CoOwnership(CrudClient crud, DatabaseSession session, ILogger<CoOwnership> log) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (session.User is not null)
        {
            try
            {
                session.ActsFor(await crud.OwnersAsync(context.RequestAborted));
            }
            catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !context.RequestAborted.IsCancellationRequested))
            {
                // Only what is theirs alone is shown until it answers again.
                LogNotKnown(log, e);
            }
        }
        await next(context);
    }

    [LoggerMessage(1, LogLevel.Warning, "fbmcp-crud could not be asked with whom a user owns houses. Conversations of such houses are left out.")]
    private static partial void LogNotKnown(ILogger log, Exception e);
}
