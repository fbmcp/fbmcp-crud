// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;

namespace Fbmcp.Messages.Data;

/// <summary>
/// A conversation with a guest at a booking platform. Which stay and person it is about is asked of fbmcp-crud each time,
/// because both can change there.
/// </summary>
public sealed class Conversation : IOwned
{
    /// <summary>The channel manager's id.</summary>
    public string Id { get; set; } = "";

    /// <summary>The owner's Keycloak subject.</summary>
    public string OwnerId { get; set; } = "";

    public Guid HouseId { get; set; }

    /// <summary>The platform's name, such as Airbnb.</summary>
    public string Platform { get; set; } = "";

    public Sealed? GuestName { get; set; }

    /// <summary>The platform takes no more messages in it.</summary>
    public bool Closed { get; set; }

    public DateTimeOffset LastAt { get; set; }
    public DateTimeOffset? LastGuestAt { get; set; }
    public DateTimeOffset? LastOwnerAt { get; set; }

    /// <summary>When the owner last opened it.</summary>
    public DateTimeOffset? SeenAt { get; set; }

    /// <summary>When the owner said that no answer is needed. A later message of the guest needs one again.</summary>
    public DateTimeOffset? DoneAt { get; set; }

    /// <summary>Everything that was said is here, so a reading may stop where it meets what is known.</summary>
    public bool Complete { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>When to read it again, although nothing was announced.</summary>
    public DateTimeOffset? ReadAgainAt { get; set; }

    /// <summary>The message in it, or an earlier one that nobody answered, speaks of a danger to someone.</summary>
    public bool Urgent { get; set; }

    /// <summary>The <see cref="LastGuestAt"/> that the draft answers. Another one: it is out of date.</summary>
    public DateTimeOffset? DraftFor { get; set; }

    public DraftState? DraftState { get; set; }

    /// <summary>The draft with what the guest asks, as JSON.</summary>
    public Sealed? Draft { get; set; }

    /// <summary>A fingerprint, made with the owner's key, of the facts and the stay that the draft was written from.</summary>
    public string? DraftBasis { get; set; }

    /// <summary>How many answers of the model could not be used.</summary>
    public int DraftAttempts { get; set; }

    public DateTimeOffset? DraftRetryAt { get; set; }

    /// <summary>Until then it is being worked on.</summary>
    public DateTimeOffset? DraftClaimedUntil { get; set; }

    public List<Message> Messages { get; } = [];
}

public enum DraftState
{
    /// <summary>It waits for the model, or the model is at it.</summary>
    Writing,

    /// <summary>There is a draft to read.</summary>
    Ready,

    /// <summary>Only the owner can answer.</summary>
    Yours,

    /// <summary>There is nothing to answer, or no draft could be made.</summary>
    Nothing,
}

public enum MessageFrom
{
    Guest,
    Owner,
    Platform,
}

public enum MessageState
{
    /// <summary>It is in the conversation.</summary>
    Said,

    /// <summary>The owner's message is on its way.</summary>
    Sending,

    /// <summary>There was no clear answer. The conversation is read to see whether it arrived.</summary>
    Unsure,

    /// <summary>It did not arrive.</summary>
    NotSent,
}

public sealed class Message
{
    /// <summary>For the owner's own messages the portal chooses it, so that pressing twice sends once.</summary>
    public Guid Id { get; set; }

    public string ConversationId { get; set; } = "";
    public Conversation? Conversation { get; set; }

    /// <summary>The channel manager's id; null: not known yet.</summary>
    public string? ExternalId { get; set; }

    public MessageFrom From { get; set; }
    public MessageState State { get; set; }
    public Sealed? Text { get; set; }
    public DateTimeOffset At { get; set; }

    /// <summary>The addresses of the files that came with it, as JSON; null: there are none.</summary>
    public Sealed? Files { get; set; }

    /// <summary>The guest asks before booking: this message has no words, but the stay they would like.</summary>
    public bool Inquiry { get; set; }

    public DateOnly? CheckIn { get; set; }
    public DateOnly? CheckOut { get; set; }
    public int? Guests { get; set; }

    /// <summary>Where the files that came with it are, as the channel manager wrote it.</summary>
    public IReadOnlyList<string> FileList() => Files is null ? [] : JsonSerializer.Deserialize<List<string>>(Files.Text)!;

    public void SetFiles(IReadOnlyList<string> files) => Files = files.Count == 0 ? null : JsonSerializer.Serialize(files);
}
