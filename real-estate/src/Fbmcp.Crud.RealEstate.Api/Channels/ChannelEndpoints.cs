// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// The routes that put a house on the booking platforms and take it off them, and the one where Channex announces news.
/// </summary>
internal static class ChannelEndpoints
{
    public const string SecretHeader = "X-Channex-Webhook-Secret";

    public static void Map(RouteGroupBuilder api, WebApplication app)
    {
        ChannelWake wake = app.Services.GetRequiredService<ChannelWake>();
        app.Use(async (http, next) =>
        {
            await next(http);
            // What an owner saves may have to be sent, and an announcement tells what to read. It is saved by now.
            if (!HttpMethods.IsGet(http.Request.Method) && http.Request.Path.StartsWithSegments("/api", StringComparison.Ordinal))
            {
                wake.Now();
            }
        });

        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/channel").WithTags("Channel");
        g.MapGet("", Get).WithName("getChannel");
        g.MapPost("", Open).WithName("openChannel");
        g.MapDelete("", Close).WithName("closeChannel");
        g.MapPost("/link", Link).WithName("linkChannelAccount");
        g.MapPost("/check", Check).WithName("checkChannel");
        g.MapPost("/requests/{requestId}/answer", Answer).WithName("answerChannelRequest");

        ChannexOptions o = app.Services.GetRequiredService<ChannexOptions>();
        if (o.Enabled && !string.IsNullOrEmpty(o.WebhookSecret))
        {
            byte[] secret = SHA256.HashData(Encoding.UTF8.GetBytes(o.WebhookSecret));
            // Channex has no portal user: its secret is its sign-in. Of the message only its kind and the property are read,
            // to look there now. What happened is always asked of Channex itself. No limit of calls: Channex promises to repeat
            // only what fails with a 5xx, so an announcement that is turned away with a 429 may be lost.
            app.MapPost("/api/v1/channel-events", async (HttpContext http, ChannelAnnouncements announcements) =>
                {
                    byte[] given = SHA256.HashData(Encoding.UTF8.GetBytes(http.Request.Headers[SecretHeader].ToString()));
                    if (!CryptographicOperations.FixedTimeEquals(given, secret))
                    {
                        return Results.Unauthorized();
                    }
                    await announcements.NoteAsync(http.Request.Body, http.RequestAborted);
                    return Results.NoContent();
                })
                .WithMetadata(new RequestSizeLimitAttribute(1024 * 1024))
                .AllowAnonymous()
                .WorksAcrossUsers()
                .ExcludeFromDescription();
        }
    }

    private static async Task<Results<Ok<ChannelStatusDto>, NotFound>> Get(Guid houseId, ClaimsPrincipal user, ChannelService channel, CancellationToken ct) =>
        (await channel.GetAsync(user.Caller(), houseId, ct)).Ok();

    /// <summary>Lets the platforms sell the house. The answer lists the details it still needs, by field.</summary>
    private static async Task<Results<Ok<ChannelStatusDto>, ValidationProblem, NotFound, Conflict<string>>> Open(
        Guid houseId, ClaimsPrincipal user, ChannelService channel, CancellationToken ct) =>
        (await channel.OpenAsync(user.Caller(), houseId, ct)).Ok();

    /// <summary>Closes every night on the platforms. Bookings already made there stay, and their changes still arrive.</summary>
    private static async Task<Results<Ok<ChannelStatusDto>, NotFound>> Close(
        Guid houseId, ClaimsPrincipal user, ChannelService channel, CancellationToken ct) =>
        (await channel.CloseAsync(user.Caller(), houseId, ct)).Ok();

    /// <summary>
    /// The address of the channel manager's page where the owner links their Airbnb or Booking.com account. It opens once.
    /// Until the first account's bookings are read, every night of the house is closed there.
    /// </summary>
    private static async Task<Results<Ok<ChannelPageDto>, NotFound, Conflict<string>>> Link(
        Guid houseId, ClaimsPrincipal user, ChannelService channel, CancellationToken ct) =>
        (await channel.LinkAsync(user.Caller(), houseId, ct)).Ok();

    /// <summary>Asks the channel manager for news now, without an announcement.</summary>
    private static async Task<Results<NoContent, NotFound>> Check(Guid houseId, ClaimsPrincipal user, ChannelService channel, CancellationToken ct) =>
        (await channel.CheckAsync(user.Caller(), houseId, ct)).NoContent();

    /// <summary>Answers a guest who waits. A yes to nights that are taken here is refused; an inquiry can only get a yes.</summary>
    private static async Task<Results<NoContent, ValidationProblem, NotFound, Conflict<string>>> Answer(
        Guid houseId, string requestId, ChannelAnswerInput body, ClaimsPrincipal user, ChannelService channel, CancellationToken ct) =>
        (await channel.AnswerAsync(user.Caller(), houseId, requestId, body, ct)).NoContent();
}
