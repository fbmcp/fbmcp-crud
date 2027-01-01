// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Messages.Data;

/// <summary>
/// What the two accounts of the database may do. A user's requests see and write only that user's conversations, whatever a
/// query asks for. The worker reads and drafts for all owners.
/// </summary>
internal static class DatabaseRules
{
    public static RowRules All { get; } = new RowRules()
        // Only the houses' service knows who owns a house together. It is asked at each request.
        .OwnersTogether()
        .Owned("owner_keys", user: Rights.Read | Rights.Add, worker: Rights.Read | Rights.Add)
        .Owned("conversations", user: Rights.Read | Rights.Change)
        .Owned("messages")
        // Everything of a person who deletes their account. Only the worker may call it.
        .Function("forget_person(text)")
        // Only an admin's request changes it.
        .Common("ai_choice", Rights.Read | Rights.Change, Rights.Read);
}
