// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers about the people who help an owner.

/// <param name="SeesContacts">Coordinators only: how to reach guests and tenants.</param>
/// <param name="SeesCodes">The codes of doors and lockers.</param>
/// <param name="Role">A co-owner gets the houses too, with everything in them, and not only work at them.</param>
/// <param name="HouseIds">All with the same owners.</param>
public sealed record InvitationInput(string Email, string? Name, HouseRole Role, IReadOnlyList<Guid> HouseIds, bool SeesContacts, bool SeesCodes);

/// <param name="Ownership">The group of owners whose houses they are; null: the user's alone.</param>
public sealed record InvitationDto(
    Guid Id, Guid? Ownership, string Email, string? Name, HouseRole Role, IReadOnlyList<Guid> HouseIds, bool SeesContacts, bool SeesCodes, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>What someone may do at one house.</summary>
public sealed record MemberHouse(Guid HouseId, HouseRole Role, bool SeesContacts, bool SeesCodes);

/// <param name="Ownership">The group of owners whom they help; null: the user alone.</param>
public sealed record TeamPersonDto(Guid Id, Guid? Ownership, string? Name, string Email, IReadOnlyList<MemberHouse> Houses, DateTimeOffset AddedAt);

/// <summary>A full replacement: a house that is left out is taken away.</summary>
public sealed record TeamPersonInput(string? Name, IReadOnlyList<MemberHouse> Houses);

/// <summary>Some people who own houses together.</summary>
/// <param name="Manages">The user is the one who manages them.</param>
public sealed record OwnershipDto(Guid Id, bool Manages, IReadOnlyList<Guid> HouseIds, IReadOnlyList<CoOwnerDto> Owners);

/// <param name="Manages">They alone delete a house and say who owns it. When they go, the one who is there the longest takes over.</param>
public sealed record CoOwnerDto(Guid Id, string Email, bool You, bool Manages, DateTimeOffset AddedAt);

/// <summary>Everyone who helps the user, whom they own houses with, and the invitations that nobody accepted yet.</summary>
public sealed record TeamDto(IReadOnlyList<TeamPersonDto> People, IReadOnlyList<InvitationDto> Invitations, IReadOnlyList<OwnershipDto> Ownerships);

/// <summary>Someone looked at a code.</summary>
/// <param name="Person">Null: they do not help the owner any more.</param>
/// <param name="Code">What it opens; null: the code was deleted.</param>
public sealed record CodeViewDto(Guid Id, Guid HouseId, string? Person, string? Code, DateTimeOffset At);

/// <param name="Token">The secret of the link in the email.</param>
public sealed record AcceptInput(string Token);

/// <summary>What the user is from now on, at the houses of the invitation.</summary>
public sealed record AcceptedDto(HouseRole Role);

internal static class TeamMapping
{
    public static string Called(this TeamPerson p) => p.Name?.Text ?? p.Email.Text;
}
