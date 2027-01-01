// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Messages.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Fbmcp.Messages.Conversations;

/// <summary>
/// Sends the exact text that the signed-in owner wrote. It is saved before it goes out, and it goes out once: when no clear
/// answer comes back, the conversation is read to see whether it arrived, and the owner decides.
/// </summary>
internal sealed class Writer(MessagesDbContext db, CrudClient crud, TimeProvider time)
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);

    /// <returns>Why it was not sent; null: it was, or it is being checked.</returns>
    public async Task<string?> WriteAsync(string conversation, Guid id, string text)
    {
        if (await BeginAsync(conversation, id, text) is not { } begun)
        {
            return null;
        }
        if (begun.Length > 0)
        {
            return begun;
        }
        WriteResult result = await crud.WriteAsync(conversation, text);
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync();
        // Its house may have been deleted meanwhile.
        if (await Reader.LockAsync(db, conversation, CancellationToken.None) is not { } c || await db.Messages.FirstOrDefaultAsync(m => m.Id == id) is not { } message)
        {
            return result.Error;
        }
        DateTimeOffset now = time.GetUtcNow();
        if (result.Outcome == WriteOutcome.NotSent)
        {
            db.Messages.Remove(message);
        }
        else if (result.Outcome == WriteOutcome.Sent)
        {
            if (result.MessageId is { Length: <= 64 } sent && message.ExternalId is null)
            {
                // A reading may have met it already, with other words than were sent.
                await db.Messages.Where(m => m.ConversationId == conversation && m.ExternalId == sent).ExecuteDeleteAsync();
                message.ExternalId = sent;
            }
            message.State = MessageState.Said;
            Reader.Count(c, message);
            c.SeenAt = now;
        }
        else if (message.State == MessageState.Sending)
        {
            message.State = MessageState.Unsure;
            c.ReadAgainAt = now + Look;
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return result.Outcome == WriteOutcome.NotSent ? result.Error ?? "The message was not sent." : null;
    }

    /// <summary>Saves it as on its way.</summary>
    /// <returns>Null: it is known already. Empty: it may go out. Otherwise why it may not.</returns>
    private async Task<string?> BeginAsync(string conversation, Guid id, string text)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync();
        if (await Reader.LockAsync(db, conversation, CancellationToken.None) is not { } c)
        {
            return "This conversation is gone.";
        }
        if (await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id) is { } before)
        {
            return before.ConversationId == conversation && Reader.Same(before.Text?.Text, text) ? null : "Write the message again.";
        }
        if (c.Closed)
        {
            return "The booking platform has closed this conversation.";
        }
        List<Message> open = await db.Messages.Where(m => m.ConversationId == conversation && m.State != MessageState.Said).ToListAsync();
        List<Message> same = open.FindAll(m => Reader.Same(m.Text?.Text, text));
        if (same.Exists(m => m.State != MessageState.NotSent))
        {
            return "The same message is on its way. We are checking whether it arrived.";
        }
        db.Messages.RemoveRange(same);
        db.Messages.Add(new Message { Id = id, ConversationId = conversation, From = MessageFrom.Owner, State = MessageState.Sending, Text = text, At = time.GetUtcNow() });
        // If this service stops before the answer comes, the conversation is still looked at.
        DateTimeOffset look = time.GetUtcNow() + Reader.Lost + Look;
        c.ReadAgainAt = c.ReadAgainAt < look ? c.ReadAgainAt : look;
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another user's message has this id. The row rules hide it, so only the database could tell.
            return "Write the message again.";
        }
        await tx.CommitAsync();
        // While it is on its way, a reading may change these rows.
        db.ChangeTracker.Clear();
        return "";
    }
}
