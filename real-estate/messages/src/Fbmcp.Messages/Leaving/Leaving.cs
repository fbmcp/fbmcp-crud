// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Fbmcp.Messages.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Messages.Leaving;

/// <summary>
/// Removes the conversations of a person who deletes their account. They are asked for after the houses are gone, so no
/// message of theirs arrives any more.
/// </summary>
internal sealed class MessagesLeaver(MessagesDbContext db) : IForgetsPeople
{
    public async Task<string?> ForgetAsync(string userId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT forget_person({userId})", ct);
        return null;
    }
}

/// <param name="Messages">Days after a message was written. The installation sets it; the same counts for everyone.</param>
internal sealed record KeepingOptions(int Messages)
{
    public static KeepingOptions Read(IConfiguration config) => new(config.KeepingDays("Messages", 365));
}

/// <summary>
/// Deletes old messages. A conversation goes with its last one. When a new message comes to it later, the platform gives
/// the old ones again, and they are deleted the next day.
/// </summary>
internal sealed class OldMessages(MessagesDbContext db, KeepingOptions keep, TimeProvider time) : IDeletesOld
{
    public async Task RunAsync(CancellationToken ct)
    {
        DateTimeOffset old = time.GetUtcNow().AddDays(-keep.Messages);
        await db.Messages.Where(m => m.At < old).ExecuteDeleteAsync(ct);
        await db.Conversations.Where(c => c.LastAt < old).ExecuteDeleteAsync(ct);
    }
}

/// <summary>What goes into the copy that users get of everything about them.</summary>
internal static class MessagesOwnData
{
    public static OwnData<MessagesDbContext> All { get; } = new OwnData<MessagesDbContext>()
        .Name("ConversationId", "guest", async (db, ct) =>
            (await db.Conversations.AsNoTracking().ToListAsync(ct)).Where(c => c.GuestName is not null).ToDictionary(c => c.Id, c => c.GuestName!.Text, StringComparer.Ordinal))
        .Table<Conversation>("Conversations",
            ["Complete", "ReadAt", "ReadAgainAt", "DraftFor", "DraftState", "DraftBasis", "DraftAttempts", "DraftRetryAt", "DraftClaimedUntil"])
        .Table<Message>("Messages")
        .Without<AiChoice>("It is about the whole installation and nobody in particular.");
}
