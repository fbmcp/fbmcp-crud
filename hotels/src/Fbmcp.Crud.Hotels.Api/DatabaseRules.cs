// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.Hotels.Api;

/// <summary>What the two accounts of the database may do. Budgets and events are reached through their hotel only.</summary>
internal static class DatabaseRules
{
    public static RowRules All { get; } = new RowRules()
        .Owned("properties", worker: Rights.None)
        .Common("budgets", Rights.All, Rights.None)
        .Common("events", Rights.All, Rights.None);
}
