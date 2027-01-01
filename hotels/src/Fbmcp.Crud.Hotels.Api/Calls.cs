// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Collections.Frozen;
using Fbmcp.Auth;

namespace Fbmcp.Crud.Hotels.Api;

/// <summary>
/// The permission of each call of <c>/api/v1</c>, by operation id. Each of them sees only the signed-in user's properties.
/// A call that is not listed is refused to everyone.
/// </summary>
internal static class Calls
{
    private static readonly string[] Records =
    [
        "listProperties", "createProperty", "updateProperty", "deleteProperty",
        "listBudgets", "upsertBudget", "deleteBudget",
        "listEvents", "createEvent", "deleteEvent",
    ];

    public static readonly FrozenDictionary<string, string> ByOperation =
        Records.ToFrozenDictionary(id => id, _ => Permissions.RecordsUse, StringComparer.Ordinal);
}
