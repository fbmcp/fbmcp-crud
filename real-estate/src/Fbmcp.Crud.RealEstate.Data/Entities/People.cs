// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// A guest or a tenant of one owner. What they are called and how to reach them is on their stays, so correcting a stay
/// leaves nothing old behind. Someone without a stay is not kept.
/// </summary>
public sealed class Person : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public enum PersonMarkKind { Name, Phone, Email }

/// <summary>
/// What a person can be recognised by, written so that two spellings of it are equal. Each belongs to the stay it came with.
/// The database compares fingerprints and never sees a name, a phone number or an email.
/// </summary>
public sealed class PersonMark : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public Guid PersonId { get; set; }
    public Guid? BookingId { get; set; }
    public Guid? TenancyId { get; set; }
    public PersonMarkKind Kind { get; set; }

    /// <summary>Made with the owner's key: the same for the same value, and nothing for anyone else.</summary>
    public string Fingerprint { get; set; } = "";

    /// <summary>For a name only: two names can agree without being the same, so its words are needed.</summary>
    public Sealed? Name { get; set; }
}
