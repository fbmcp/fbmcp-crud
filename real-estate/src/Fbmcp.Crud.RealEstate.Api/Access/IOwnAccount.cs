// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The account of whoever is signed in, at fbmcp-a.</summary>
internal interface IOwnAccount
{
    /// <summary>The email address that the user has proved to be theirs; null: none.</summary>
    Task<string?> EmailAsync(CancellationToken ct);

    /// <summary>Gives someone who was only invited what every owner has, before their first house is saved.</summary>
    Task BecomeOwnerAsync(CancellationToken ct);
}
