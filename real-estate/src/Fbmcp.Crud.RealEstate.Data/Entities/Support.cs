// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// An owner lets someone of the support look at some houses, for a short time. The owner gives them a code, of which only the
/// hash is kept. The first who uses it is the only one who can.
/// </summary>
public sealed class SupportVisit : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public byte[] CodeHash { get; set; } = [];

    /// <summary>The Keycloak subject of the owner who allowed it.</summary>
    public string AllowedBy { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }

    /// <summary>When an owner ended it before its time.</summary>
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>The Keycloak subject of whoever of the support used the code; null: nobody yet.</summary>
    public string? StaffId { get; set; }

    public List<SupportVisitHouse> Houses { get; } = [];
    public List<SupportLook> Looks { get; } = [];
}

public sealed class SupportVisitHouse
{
    public Guid VisitId { get; set; }
    public Guid HouseId { get; set; }
}

/// <summary>The support looked at a house. The database writes it when it gives the house out.</summary>
public sealed class SupportLook
{
    public Guid Id { get; set; }
    public Guid VisitId { get; set; }

    /// <summary>Null: they used the code and saw the names of the houses.</summary>
    public Guid? HouseId { get; set; }

    public DateTimeOffset At { get; set; }
}
