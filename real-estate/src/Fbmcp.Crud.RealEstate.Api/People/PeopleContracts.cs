// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

/// <summary>How to reach a guest or a tenant. It replaces what was there; a value left out is removed.</summary>
/// <param name="Phone">With its country code, such as +44 20 7946 0000: only then can the person be recognised by it.</param>
public sealed record StayContactInput(string? Email = null, string? Phone = null);

/// <summary>Who stays: how to reach them, and their other stays with the same owner.</summary>
/// <param name="Code">What the guest or tenant can give to say which stay is theirs.</param>
/// <param name="Email">From a platform, often an address that forwards to the guest.</param>
/// <param name="Message">What the guest or the platform wrote with the booking.</param>
/// <param name="OtherStays">The same person's other stays, the latest first.</param>
/// <param name="MaybeSame">
/// The latest stay of up to three others who may be the same person: they have the same phone, email or full name. Nobody
/// is taken for someone else by a name alone; the owner decides.
/// </param>
public sealed record StayContactDto(
    string Code, string? Email, string? Phone, string? Message, IReadOnlyList<OtherStayDto> OtherStays, IReadOnlyList<OtherStayDto> MaybeSame);

/// <param name="To">Null: no end is agreed.</param>
public sealed record OtherStayDto(Guid Id, StayKind Kind, Guid HouseId, string HouseName, string Name, DateOnly From, DateOnly? To, bool Cancelled);

/// <param name="StayId">A booking or tenancy of the other person, in any of the owner's houses.</param>
public sealed record SamePersonInput(Guid StayId);

public enum StayKind { Booking, Tenancy }

/// <summary>A guest or a tenant, with the stay that is theirs. <c>To</c> is null while a tenancy has no end.</summary>
public sealed record PersonDto(Guid Id, StayKind Kind, Guid HouseId, string Name, DateOnly From, DateOnly? To, bool Cancelled);
