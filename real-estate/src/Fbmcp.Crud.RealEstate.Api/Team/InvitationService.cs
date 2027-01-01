// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Buffers.Text;
using System.Security.Cryptography;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// Invitations to help an owner. Each goes to an email address, works once, for the account with that address, and ends
/// after <see cref="Lasts"/>.
/// </summary>
internal sealed class InvitationService(RealEstateDbContext db, HouseAccess access, IPortalMail mail, IOwnAccount account, InvitationAcceptance acceptance, TimeProvider time)
{
    public static readonly TimeSpan Lasts = TimeSpan.FromDays(7);

    /// <summary>The most people who may help one owner.</summary>
    public const int MaxPeople = 200;

    /// <summary>So that no account can be used to send emails to many strangers. Those that were taken back count too.</summary>
    public const int MaxPerDay = 30;

    public async Task<Outcome<InvitationDto>> InviteAsync(Caller caller, InvitationInput body, CancellationToken ct)
    {
        string? email = TeamQueries.Address(body.Email);
        List<Guid> houses = [.. (body.HouseIds ?? []).Distinct()];
        Checks checks = new Checks()
            .That(email is not null, "email", "An email address.")
            .MaxLength("name", body.Name, 100)
            .Defined("role", body.Role)
            .That(houses.Count > 0, "houseIds", "Pick at least one house.")
            .That(body.Role != HouseRole.CoOwner || !body.SeesCodes, "seesCodes", "An owner sees everything.")
            .That(body.Role == HouseRole.Coordinator || !body.SeesContacts, "seesContacts", "Only a coordinator can see contacts.");
        if (!checks.Ok)
        {
            return checks;
        }
        bool shares = body.Role == HouseRole.CoOwner;
        List<string> owners = await access.Houses(caller, shares ? HouseAction.ShareHouse : HouseAction.ChangeTeam).Where(h => houses.Contains(h.Id)).Select(h => h.OwnerId).ToListAsync(ct);
        if (owners.Count != houses.Count)
        {
            return shares && await access.Houses(caller, HouseAction.ReadTeam).CountAsync(h => houses.Contains(h.Id), ct) == houses.Count
                ? Outcome.Refused("You own one of these houses with others. Only the one who manages it can add an owner.")
                : Outcome.Missing;
        }
        string owner = owners[0];
        if (owners.Exists(o => o != owner))
        {
            return new Checks().Add("houseIds", "These houses have different owners. Invite for each group of owners on its own.");
        }
        if (await RefusedAsync(caller, email!, owner, houses, shares, ct) is { } reason)
        {
            return Outcome.Refused(reason);
        }
        string? from = shares ? await account.EmailAsync(ct) : null;
        if (shares && from is null)
        {
            return Outcome.Refused("Your account has no confirmed email address, so the other owner could not see who you are.");
        }
        DateTimeOffset now = time.GetUtcNow(), day = now.AddDays(-1);
        if (await Mine(caller).CountAsync(i => i.InvitedBy == caller.Id && i.CreatedAt > day, ct) >= MaxPerDay)
        {
            return Outcome.Refused($"You can send {MaxPerDay} invitations a day. Try again tomorrow.");
        }
        // The newest one counts.
        await db.CloseInvitationsAsync(owner, email!, now, ct);
        byte[] token = RandomNumberGenerator.GetBytes(32);
        var i = new Invitation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = owner,
            InvitedBy = caller.Id,
            InviterEmail = from is null ? null : TeamQueries.Address(from) ?? from,
            TokenHash = SHA256.HashData(token),
            Email = email!,
            Name = string.IsNullOrWhiteSpace(body.Name) ? null : body.Name.Trim(),
            Role = body.Role,
            SeesContacts = body.SeesContacts,
            SeesCodes = body.SeesCodes,
            CreatedAt = now,
            ExpiresAt = now + Lasts,
        };
        i.Houses.AddRange(houses.Select(h => new InvitationHouse { HouseId = h }));
        db.Invitations.Add(i);
        await db.SaveChangesAsync(ct);
        if (await mail.InviteAsync(email!, body.Role, Base64Url.EncodeToString(token), i.ExpiresAt, ct) is var sent && sent != MailAnswer.Taken)
        {
            await db.Invitations.OwnedBy(owner).Where(x => x.Id == i.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClosedAt, now), CancellationToken.None);
            return sent == MailAnswer.TooMany
                ? Outcome.Refused("This address got many emails lately. Try again tomorrow.")
                : Outcome.Unavailable("The invitation could not be sent. Try again in a few minutes.");
        }
        return i.Dto(caller);
    }

    /// <summary>Why this person cannot be invited now; null: they can.</summary>
    private async Task<string?> RefusedAsync(Caller caller, string email, string owner, List<Guid> houses, bool shares, CancellationToken ct)
    {
        List<CoOwner> owners = await db.CoOwners.AsNoTracking().OwnedBy(owner).ToListAsync(ct);
        if (owners.Exists(o => o.Email.Text == email))
        {
            return "This person owns these houses already.";
        }
        if (shares)
        {
            return owners.Count >= HouseSharing.MaxOwners ? $"At most {HouseSharing.MaxOwners} people can own a house together."
                // With everyone who owns them now it stays at the platforms: only another group of owners needs a new place there.
                : (owner == caller.Id || await db.Houses.OwnedBy(owner).CountAsync(ct) != houses.Count)
                    && await db.Channels.AnyAsync(c => houses.Contains(c.HouseId) && (c.State == ChannelLinkState.Open || db.ChannelChanges.Any(x => x.HouseId == c.HouseId)), ct)
                    ? "The booking platforms can still sell one of these houses. Take it off them first and wait until they know. When the other owner has accepted, connect it again."
                : null;
        }
        List<TeamPerson> people = await db.TeamPeople.AsNoTracking().OwnedBy(owner).ToListAsync(ct);
        return people.Exists(p => p.Email.Text == email) ? "This person already helps you. Change their houses instead."
            : people.Count >= MaxPeople ? $"At most {MaxPeople} people can help you."
            : null;
    }

    private IQueryable<Invitation> Mine(Caller caller) => db.Invitations.OwnedBy(caller.Id, db.OwnersWith(caller));

    public async Task<Outcome<Done>> CancelAsync(Caller caller, Guid id, CancellationToken ct)
    {
        DateTimeOffset now = time.GetUtcNow();
        return await Mine(caller).Where(i => i.Id == id && i.ClosedAt == null && i.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.ClosedAt, now), ct) == 1 ? Outcome.Done : Outcome.Missing;
    }

    /// <summary>Gives the caller the houses of an invitation, when it was sent to the address that their account has proved to be theirs.</summary>
    public async Task<Outcome<AcceptedDto>> AcceptAsync(Caller caller, AcceptInput body, CancellationToken ct)
    {
        byte[] token = new byte[32];
        if (body.Token is not { Length: 43 } text || !Base64Url.IsValid(text) || !Base64Url.TryDecodeFromChars(text, token, out int n) || n != token.Length)
        {
            return Outcome.Missing;
        }
        return await account.EmailAsync(ct) is { } email
            ? await acceptance.AcceptAsync(caller, SHA256.HashData(token), email, ct)
            : Outcome.Refused("Your account has no confirmed email address, so an invitation cannot be accepted with it.");
    }
}
