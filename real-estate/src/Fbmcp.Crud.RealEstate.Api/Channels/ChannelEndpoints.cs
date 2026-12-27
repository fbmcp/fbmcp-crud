// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Puts a house on the booking platforms and takes it off them. A call only saves what is wanted; the worker does it.
/// </summary>
internal static partial class ChannelEndpoints
{
    public const string SecretHeader = "X-Channex-Webhook-Secret";

    public static void AddServices(IServiceCollection s, IConfiguration config)
    {
        // Read when first used, so the tests' settings count too.
        s.AddSingleton(_ => ChannexOptions.Read(config));
        s.AddSingleton<ChannelCalls>();
        s.AddScoped<ChannelClaims>();
        s.AddScoped<ChannelReceiver>();
        s.AddScoped<ChannelAccounts>();
        s.AddScoped<ChannelRequests>();
        s.AddScoped<ChannelSender>();
        s.AddScoped<ChannelReader>();
        s.AddScoped<ChannelUpkeep>();
        s.AddScoped<ChannelReviews>();
        s.AddHttpClient<ChannexClient>((sp, http) =>
            {
                ChannexOptions o = sp.GetRequiredService<ChannexOptions>();
                http.BaseAddress = o.BaseUrl;
                http.Timeout = TimeSpan.FromSeconds(30);
                http.DefaultRequestHeaders.Add("user-api-key", o.ApiKey);
            })
            // A redirect would carry the key to another address.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        if (ChannexOptions.Read(config).Enabled)
        {
            s.AddHostedService<ChannelWorker>();
        }
    }

    public static void Map(RouteGroupBuilder api, WebApplication app)
    {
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
            // to look there now. What happened is always asked of Channex itself.
            app.MapPost("/api/v1/channel-events", async (HttpContext http, RealEstateDbContext db, TimeProvider time) =>
                {
                    byte[] given = SHA256.HashData(Encoding.UTF8.GetBytes(http.Request.Headers[SecretHeader].ToString()));
                    if (!CryptographicOperations.FixedTimeEquals(given, secret))
                    {
                        return Results.Unauthorized();
                    }
                    JsonElement message = default;
                    try
                    {
                        using JsonDocument d = await JsonDocument.ParseAsync(http.Request.Body, default, http.RequestAborted);
                        message = d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement.Clone() : default;
                    }
                    catch (JsonException)
                    {
                        // Then all bookings are looked at.
                    }
                    await db.AnnouncedAsync(message, time.GetUtcNow(), http.RequestAborted);
                    return Results.NoContent();
                })
                .WithMetadata(new RequestSizeLimitAttribute(1024 * 1024))
                .AllowAnonymous()
                .RequireRateLimiting(CrudHost.RateLimitPolicy)
                .ExcludeFromDescription();
        }
    }

    private static async Task<Results<Ok<ChannelStatusDto>, NotFound>> Get(
        Guid houseId, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, CancellationToken ct) =>
        await db.Owns(user, houseId, ct) ? TypedResults.Ok(await Status(db, houseId, options, ct)) : TypedResults.NotFound();

    /// <summary>Lets the platforms sell the house. The answer lists the details it still needs, by field.</summary>
    private static async Task<Results<Ok<ChannelStatusDto>, ValidationProblem, NotFound, Conflict<string>>> Open(
        Guid houseId, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, TimeProvider time, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await db.Owned(user, houseId, ct) is not { } h)
        {
            return TypedResults.NotFound();
        }
        if (!options.Enabled)
        {
            return TypedResults.Conflict("This installation is not connected to a channel manager.");
        }
        Checks checks = ChannelHouse.Missing(h);
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        ChannelLink? link = await db.Channels.FirstOrDefaultAsync(c => c.HouseId == houseId, ct);
        if (link is not { State: ChannelLinkState.Open })
        {
            DateTimeOffset now = time.GetUtcNow();
            if (link is null)
            {
                link = new ChannelLink { HouseId = houseId, CreatedAt = now };
                db.Channels.Add(link);
            }
            await db.ChannelChanges.Where(c => c.HouseId == houseId).ExecuteDeleteAsync(ct);
            link.State = ChannelLinkState.Open;
            link.DetailsChanged = link.PropertyId is not null;
            link.LiveAt = null;
            link.NextFullAt = now.AddDays(1);
            (link.Attempts, link.RetryAt, link.SendError) = (0, null, null);
            db.QueueAll(houseId, ChannelChangeKind.Prices);
            db.QueueAll(houseId, ChannelChangeKind.Nights);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return TypedResults.Ok(await Status(db, houseId, options, ct));
    }

    /// <summary>Closes every night on the platforms. Bookings already made there stay, and their changes still arrive.</summary>
    private static async Task<Results<Ok<ChannelStatusDto>, NotFound>> Close(
        Guid houseId, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        if (await db.Channels.FirstOrDefaultAsync(c => c.HouseId == houseId, ct) is { State: ChannelLinkState.Open } link)
        {
            await db.ChannelChanges.Where(c => c.HouseId == houseId).ExecuteDeleteAsync(ct);
            link.State = ChannelLinkState.Closed;
            link.LiveAt = null;
            (link.DetailsChanged, link.Attempts, link.RetryAt, link.SendError) = (false, 0, null, null);
            if (link.RatePlanId is not null)
            {
                db.QueueAll(houseId, ChannelChangeKind.Nights);
            }
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return TypedResults.Ok(await Status(db, houseId, options, ct));
    }

    /// <summary>
    /// The address of the channel manager's page where the owner links their Airbnb or Booking.com account. It opens once.
    /// Until the first account's bookings are read, every night of the house is closed there.
    /// </summary>
    private static async Task<Results<Ok<ChannelPageDto>, NotFound, Conflict<string>>> Link(
        Guid houseId, ClaimsPrincipal user, RealEstateDbContext db, ChannexOptions options, ChannexClient channex, TimeProvider time,
        ILogger<ChannelAccounts> log, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        if (!options.Enabled)
        {
            return TypedResults.Conflict("This installation is not connected to a channel manager.");
        }
        if (await db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.HouseId == houseId, ct) is not { State: ChannelLinkState.Open, RatePlanId: not null } link)
        {
            return TypedResults.Conflict("The house is not ready yet. Try again in a moment.");
        }
        try
        {
            string group = await GroupAsync(db, channex, user.OwnerId(), ct);
            Uri page = await channex.LinkPageAsync(link.PropertyId!, group, ct);
            await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
            DateTimeOffset now = time.GetUtcNow(), until = now + ChannelAccounts.LinkTime;
            await db.Channels.Where(c => c.HouseId == houseId)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.AccountsNextAt, now).SetProperty(c => c.AccountsUntil, until), ct);
            if (!await db.ChannelAccounts.AnyAsync(a => a.HouseId == houseId && a.ImportedAt != null, ct)
                && await db.Channels.Where(c => c.HouseId == houseId && !c.NightsHeld)
                    .ExecuteUpdateAsync(u => u.SetProperty(c => c.NightsHeld, true), ct) > 0)
            {
                db.QueueAll(houseId, ChannelChangeKind.Nights);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return TypedResults.Ok(new ChannelPageDto(page));
        }
        catch (ChannexException e)
        {
            LogCallFailed(log, e, houseId);
            return TypedResults.Conflict("The page to link an account could not be opened. Try again in a moment.");
        }
    }

    /// <summary>Asks the channel manager for news now instead of within the next minute.</summary>
    private static async Task<Results<NoContent, NotFound>> Check(
        Guid houseId, ClaimsPrincipal user, RealEstateDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct))
        {
            return TypedResults.NotFound();
        }
        await db.AskAsync(houseId, time.GetUtcNow(), ct);
        return TypedResults.NoContent();
    }

    /// <summary>Answers a guest who waits. A yes to nights that are taken here is refused; an inquiry can only get a yes.</summary>
    private static async Task<Results<NoContent, ValidationProblem, NotFound, Conflict<string>>> Answer(
        Guid houseId, string requestId, ChannelAnswerInput body, ClaimsPrincipal user, RealEstateDbContext db, ChannexClient channex,
        TimeProvider time, ILogger<ChannelAccounts> log, CancellationToken ct)
    {
        if (!await db.Owns(user, houseId, ct)
            || await db.ChannelRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId && r.HouseId == houseId, ct) is not { } request)
        {
            return TypedResults.NotFound();
        }
        var checks = new Checks();
        checks.That(body.Accept || request.Kind != ChannelRequestKind.Inquiry, "accept", "An inquiry cannot be declined. Leave it, and it ends by itself.")
            .That(body.Message is null || body.Message.Length <= 1000, "message", "Write at most 1000 characters.");
        if (!checks.Ok)
        {
            return checks.Problem();
        }
        if (body.Accept && await ClashOf(db, request, ct) is { } clash)
        {
            return TypedResults.Conflict(clash);
        }
        try
        {
            string? decided = await channex.ResolveAsync(requestId, ChannelRequests.Resolution(request.Kind, body), ct);
            await db.ChannelRequests.Where(r => r.Id == requestId).ExecuteDeleteAsync(CancellationToken.None);
            await db.AskAsync(houseId, time.GetUtcNow(), CancellationToken.None);
            // The guest may have withdrawn it, or it was answered on Airbnb, and then the first answer stays.
            bool yes = decided is "accept" or "accepted", no = decided is "decline" or "declined" or "cancel" or "cancelled";
            return request.Kind != ChannelRequestKind.Inquiry && (body.Accept ? no : yes)
                ? TypedResults.Conflict($"It was already decided on Airbnb: {(yes ? "accepted" : "declined or withdrawn")}.")
                : TypedResults.NoContent();
        }
        catch (ChannexException e)
        {
            LogCallFailed(log, e, houseId);
            return TypedResults.Conflict("The answer could not be sent. Try again, or answer on Airbnb.");
        }
    }

    private static async Task<string?> ClashOf(RealEstateDbContext db, ChannelRequest r, CancellationToken ct)
    {
        if (r.CheckIn is not { } from || r.CheckOut is not { } to)
        {
            return null;
        }
        Guid? self = r.BookingId is null ? null
            : await db.Bookings.Where(b => b.ExternalId == r.BookingId).Select(b => (Guid?)b.Id).FirstOrDefaultAsync(ct);
        return await db.Clash(r.HouseId, self, from, to, ct);
    }

    /// <summary>The owner's own group, with all of their connected houses in it.</summary>
    private static async Task<string> GroupAsync(RealEstateDbContext db, ChannexClient channex, string owner, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // One at a time per owner, so a second click makes no second group.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({owner}, 0))", ct);
        ChannelOwner? group = await db.ChannelOwners.FirstOrDefaultAsync(o => o.OwnerId == owner, ct);
        if (group is null)
        {
            // Neither the owner's name nor their id is given away.
            string title = "Owner " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(owner)))[..12];
            string id = await channex.CreateAsync("groups", "group", new() { ["title"] = title }, ct);
            group = new ChannelOwner { OwnerId = owner, GroupId = id };
            db.ChannelOwners.Add(group);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        foreach (ChannelLink house in await db.Channels.Where(c => c.House!.OwnerId == owner && c.PropertyId != null && !c.Grouped).ToListAsync(ct))
        {
            await channex.JoinGroupAsync(group.GroupId, house.PropertyId!, ct);
            await db.Channels.Where(c => c.HouseId == house.HouseId).ExecuteUpdateAsync(u => u.SetProperty(c => c.Grouped, true), CancellationToken.None);
        }
        await tx.CommitAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
        return group.GroupId;
    }

    [LoggerMessage(1, LogLevel.Warning, "A call to Channex for house {House} failed.")]
    private static partial void LogCallFailed(ILogger log, Exception e, Guid house);

    private static async Task<ChannelStatusDto> Status(RealEstateDbContext db, Guid houseId, ChannexOptions options, CancellationToken ct)
    {
        ChannelLink? c = await db.Channels.AsNoTracking().FirstOrDefaultAsync(x => x.HouseId == houseId, ct);
        bool waiting = c is not null && (c.DetailsChanged || await db.ChannelChanges.AnyAsync(x => x.HouseId == houseId, ct));
        House h = await db.Houses.AsNoTracking().FirstAsync(x => x.Id == houseId, ct);
        bool held = c is { NightsHeld: true };
        List<ChannelAccount> accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.HouseId == houseId).OrderBy(a => a.Platform).ToListAsync(ct);
        List<ChannelRequestDto> requests = [];
        foreach (ChannelRequest r in await db.ChannelRequests.AsNoTracking().Where(r => r.HouseId == houseId).OrderBy(r => r.MadeAt).ToListAsync(ct))
        {
            requests.Add(new ChannelRequestDto(r.Id, r.Kind, r.GuestName, r.CheckIn, r.CheckOut, r.Guests, r.Amount, r.Currency,
                r.Kind == ChannelRequestKind.Change ? null : r.MadeAt + ChannelRequests.AnswerTime, await ClashOf(db, r, ct)));
        }
        DateTimeOffset? read = c?.PropertyId is null ? null : await db.ChannelProgress.Select(p => p.ReadAt).FirstOrDefaultAsync(ct);
        return new ChannelStatusDto(options.Enabled, c?.State, c?.RatePlanId is not null, c?.LiveAt is not null && !held, waiting,
            c?.LastSentAt, c?.LastReceivedAt, read, c?.ReceiveError ?? c?.SendError,
            [.. ChannelHouse.Missing(h).Problem().ProblemDetails.Errors.Select(p => new ChannelMissingDto(p.Key, p.Value[0]))],
            [.. accounts.Select(a => new ChannelAccountDto(a.ExternalId, a.Platform, State(a, held), a.Error))],
            requests);
    }

    private static ChannelAccountState State(ChannelAccount a, bool held) => a switch
    {
        { Active: false } => ChannelAccountState.Off,
        { WrongAmount: true } => ChannelAccountState.WrongAmount,
        { ImportedAt: null } => ChannelAccountState.Reading,
        _ => held ? ChannelAccountState.Reading : ChannelAccountState.Selling,
    };
}
