// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>
/// Puts a house on the booking platforms and takes it off them. A call only saves what is wanted; the worker does it.
/// </summary>
internal sealed partial class ChannelService(
    RealEstateDbContext db, HouseAccess access, ChannexClient channex, ChannexOptions options,
    TimeProvider time, ILogger<ChannelAccounts> log)
{
    public async Task<Outcome<ChannelStatusDto>> GetAsync(Caller caller, Guid houseId, CancellationToken ct) =>
        await access.MayAsync(caller, houseId, HouseAction.ReadChannel, ct) ? await Status(caller, houseId, ct) : Outcome.Missing;

    public async Task<Outcome<ChannelStatusDto>> OpenAsync(Caller caller, Guid houseId, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (await access.FindAsync(caller, houseId, HouseAction.ChangeChannel, ct) is not { } h)
        {
            return Outcome.Missing;
        }
        if (!options.Enabled)
        {
            return Outcome.Refused("This installation is not connected to a channel manager.");
        }
        Checks checks = ChannelHouse.Missing(h);
        if (!checks.Ok)
        {
            return checks;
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
        return await Status(caller, houseId, ct);
    }

    public async Task<Outcome<ChannelStatusDto>> CloseAsync(Caller caller, Guid houseId, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.LockCalendar(houseId, ct);
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeChannel, ct))
        {
            return Outcome.Missing;
        }
        await db.StopSellingAsync(houseId, ct);
        await tx.CommitAsync(ct);
        return await Status(caller, houseId, ct);
    }

    public async Task<Outcome<ChannelPageDto>> LinkAsync(Caller caller, Guid houseId, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeChannel, ct))
        {
            return Outcome.Missing;
        }
        if (!options.Enabled)
        {
            return Outcome.Refused("This installation is not connected to a channel manager.");
        }
        if (await db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.HouseId == houseId, ct) is not { State: ChannelLinkState.Open, RatePlanId: not null } link)
        {
            return Outcome.Refused("The house is not ready yet. Try again in a moment.");
        }
        try
        {
            string group = await GroupAsync(await db.OwnerOfAsync(houseId, ct), ct);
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
            return new ChannelPageDto(page);
        }
        catch (ChannexException e)
        {
            LogCallFailed(e, houseId);
            return Outcome.Refused("The page to link an account could not be opened. Try again in a moment.");
        }
    }

    public async Task<Outcome<Done>> CheckAsync(Caller caller, Guid houseId, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ReadChannel, ct))
        {
            return Outcome.Missing;
        }
        await db.AskAsync(houseId, time.GetUtcNow(), ct);
        return Outcome.Done;
    }

    public async Task<Outcome<Done>> AnswerAsync(Caller caller, Guid houseId, string requestId, ChannelAnswerInput body, CancellationToken ct)
    {
        if (!await access.MayAsync(caller, houseId, HouseAction.ChangeChannel, ct)
            || await db.ChannelRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId && r.HouseId == houseId, ct) is not { } request)
        {
            return Outcome.Missing;
        }
        var checks = new Checks();
        checks.That(body.Accept || request.Kind != ChannelRequestKind.Inquiry, "accept", "An inquiry cannot be declined. Leave it, and it ends by itself.")
            .That(body.Message is null || body.Message.Length <= 1000, "message", "Write at most 1000 characters.");
        if (!checks.Ok)
        {
            return checks;
        }
        if (body.Accept && await ClashOf(request, ct) is { } clash)
        {
            return Outcome.Refused(clash);
        }
        try
        {
            string? decided = await channex.ResolveAsync(requestId, ChannelRequests.Resolution(request.Kind, body), ct);
            await db.ChannelRequests.Where(r => r.Id == requestId).ExecuteDeleteAsync(CancellationToken.None);
            DateTimeOffset now = time.GetUtcNow();
            await db.AskAsync(houseId, now, CancellationToken.None);
            await db.RequestsChangedAsync(now, CancellationToken.None);
            // The guest may have withdrawn it, or it was answered on Airbnb, and then the first answer stays.
            bool yes = decided is "accept" or "accepted", no = decided is "decline" or "declined" or "cancel" or "cancelled";
            return request.Kind != ChannelRequestKind.Inquiry && (body.Accept ? no : yes)
                ? Outcome.Refused($"It was already decided on Airbnb: {(yes ? "accepted" : "declined or withdrawn")}.")
                : Outcome.Done;
        }
        catch (ChannexException e)
        {
            LogCallFailed(e, houseId);
            return Outcome.Refused("The answer could not be sent. Try again, or answer on Airbnb.");
        }
    }

    private async Task<string?> ClashOf(ChannelRequest r, CancellationToken ct)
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
    private async Task<string> GroupAsync(string owner, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // One at a time per owner, so a second click makes no second group.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({owner}, 0))", ct);
        ChannelOwner? group = await db.ChannelOwners.OwnedBy(owner).FirstOrDefaultAsync(ct);
        if (group is null)
        {
            // Neither the owner's name nor their id is given away.
            string title = "Owner " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(owner)))[..12];
            string id = await channex.CreateAsync("groups", "group", new() { ["title"] = title }, ct);
            group = new ChannelOwner { OwnerId = owner, GroupId = id };
            db.ChannelOwners.Add(group);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        IQueryable<House> theirs = db.Houses.OwnedBy(owner);
        foreach (ChannelLink house in await db.Channels.Where(c => theirs.Any(h => h.Id == c.HouseId) && c.PropertyId != null && !c.Grouped).ToListAsync(ct))
        {
            await channex.JoinGroupAsync(group.GroupId, house.PropertyId!, ct);
            await db.Channels.Where(c => c.HouseId == house.HouseId).ExecuteUpdateAsync(u => u.SetProperty(c => c.Grouped, true), CancellationToken.None);
        }
        await tx.CommitAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
        return group.GroupId;
    }

    [LoggerMessage(1, LogLevel.Warning, "A call to Channex for house {House} failed.")]
    private partial void LogCallFailed(Exception e, Guid house);

    private async Task<ChannelStatusDto> Status(Caller caller, Guid houseId, CancellationToken ct)
    {
        ChannelLink? c = await db.Channels.AsNoTracking().FirstOrDefaultAsync(x => x.HouseId == houseId, ct);
        bool waiting = c is not null && (c.DetailsChanged || await db.ChannelChanges.AnyAsync(x => x.HouseId == houseId, ct));
        House h = await access.Houses(caller, HouseAction.ReadChannel).AsNoTracking().FirstAsync(x => x.Id == houseId, ct);
        bool held = c is { NightsHeld: true };
        List<ChannelAccount> accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.HouseId == houseId).OrderBy(a => a.Platform).ToListAsync(ct);
        List<ChannelRequestDto> requests = [];
        foreach (ChannelRequest r in await db.ChannelRequests.AsNoTracking().Where(r => r.HouseId == houseId).OrderBy(r => r.MadeAt).ToListAsync(ct))
        {
            requests.Add(new ChannelRequestDto(r.Id, r.Kind, r.GuestName.Text, r.CheckIn, r.CheckOut, r.Guests, r.Amount, r.Currency,
                r.Kind == ChannelRequestKind.Change ? null : r.MadeAt + ChannelRequests.AnswerTime, await ClashOf(r, ct)));
        }
        DateTimeOffset? read = c?.PropertyId is null ? null : await db.ChannelProgress.Select(p => p.ReadAt).FirstOrDefaultAsync(ct);
        return new ChannelStatusDto(options.Enabled, c?.State, c?.RatePlanId is not null, c?.LiveAt is not null && !held, waiting,
            c?.LastSentAt, c?.LastReceivedAt, read, c?.ReceiveError ?? c?.SendError,
            [.. ChannelHouse.Missing(h).Errors.Select(p => new ChannelMissingDto(p.Key, p.Value[0]))],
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
