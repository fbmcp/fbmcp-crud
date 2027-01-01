// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// One of several people who own houses together. Such houses belong to an id of their own, which is no user's, with its own
/// key, guests and helpers. So nobody sees a house that they do not share, and no one of them is needed for the others.
/// </summary>
public sealed class CoOwner : IOwned
{
    public Guid Id { get; set; }

    /// <summary>The id under which they own together.</summary>
    public string OwnerId { get; set; } = "";

    /// <summary>The Keycloak subject of the person.</summary>
    public string UserId { get; set; } = "";

    public Sealed Email { get; set; } = "";

    /// <summary>They alone delete a house and say who owns it with them. The database passes it on to the oldest one when they go.</summary>
    public bool Manages { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>An owner who was several people and whose last one deleted their account. Its key has to be destroyed.</summary>
public sealed class EndedOwner : IOwned
{
    public string OwnerId { get; set; } = "";
    public string UserId { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
