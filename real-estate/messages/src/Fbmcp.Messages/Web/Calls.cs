// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Collections.Frozen;
using Fbmcp.Auth;
using Fbmcp.Auth.Database;

namespace Fbmcp.Messages.Web;

/// <summary>
/// The permission of each call of <c>/api/v1</c>, by operation id. Those of the records see only the signed-in user's conversations.
/// A call that is not listed is refused to everyone.
/// </summary>
internal static class Calls
{
    private static readonly string[] Records =
    [
        "listConversations", "getMessagesSummary", "checkMessages", "getConversation", "openConversation",
        "markConversationDone", "writeMessage", "getMessageFile", KeepingPeriodEndpoints.Call,
    ];

    /// <summary>What counts for the whole installation: admins only.</summary>
    private static readonly string[] Installation = ["getMessageAi", "saveMessageAi"];

    /// <summary>A copy of everything a user has. It needs a sign-in that is not long ago.</summary>
    private static readonly string[] Own = [OwnDataEndpoints.Call];

    public static readonly FrozenDictionary<string, string> ByOperation =
        Records.Select(id => (id, Permissions.RecordsUse)).Concat(Own.Select(id => (id, Permissions.AccountManage)))
            .Concat(Installation.Select(id => (id, Permissions.AiManage)))
            .ToFrozenDictionary(c => c.id, c => c.Item2, StringComparer.Ordinal);
}
