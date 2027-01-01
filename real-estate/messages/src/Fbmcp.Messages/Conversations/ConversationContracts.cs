// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Messages.Data;
using Fbmcp.Messages.Drafts;

namespace Fbmcp.Messages.Conversations;

/// <summary>A part of a list, and how many the whole list has: a reader always sees when there is more.</summary>
public sealed record PageOf<T>(IReadOnlyList<T> Items, int Total);

/// <param name="HouseName">Null: it cannot be asked at this moment.</param>
/// <param name="Booking">Null: a question before booking, or the booking is not known yet.</param>
/// <param name="Waiting">The guest wrote last, and the owner has neither answered nor said that no answer is needed.</param>
/// <param name="Unread">The guest wrote since the owner last opened it.</param>
/// <param name="Urgent">It waits, and the guest speaks of a danger to someone.</param>
/// <param name="Closed">The platform takes no more messages in it.</param>
public sealed record ConversationDto(
    string Id, Guid HouseId, string? HouseName, ConversationBooking? Booking, string Platform, string? GuestName,
    bool Waiting, bool Unread, bool Urgent, bool Closed, DateTimeOffset LastAt, MessageDto? Last);

/// <param name="Files">How many files came with it. They are numbered from 0.</param>
/// <param name="Inquiry">What the guest asks for before booking; such a message has no words.</param>
public sealed record MessageDto(Guid Id, MessageFrom From, MessageState State, string? Text, DateTimeOffset At, int Files, MessageInquiry? Inquiry);

public sealed record MessageInquiry(DateOnly? CheckIn, DateOnly? CheckOut, int? Guests);

/// <param name="Messages">The newest ones, in the order they were said.</param>
/// <param name="Total">How many the conversation has.</param>
/// <param name="Draft">Null: nothing waits for an answer, or no answer could be drafted.</param>
public sealed record ConversationDetail(ConversationDto Conversation, IReadOnlyList<MessageDto> Messages, int Total, DraftDto? Draft);

public enum DraftStatus
{
    /// <summary>It is not there yet.</summary>
    Writing,

    /// <summary>There is a text to read.</summary>
    Ready,

    /// <summary>Only the owner can answer.</summary>
    Yours,
}

/// <summary>An answer that the model suggests to what the guest wrote last. It goes out only if the owner sends it.</summary>
/// <param name="Text">Null unless it is <c>ready</c>.</param>
/// <param name="English">Null: the text is in English.</param>
/// <param name="Questions">What the guest asks, and the fact that answers it.</param>
public sealed record DraftDto(DraftStatus Status, string? Text, string? English, IReadOnlyList<DraftQuestion> Questions, IReadOnlyList<DraftWarning> Warnings);

/// <param name="On">Whether this installation reads guests' messages; null: it cannot be asked at this moment.</param>
/// <param name="Waiting">How many conversations wait for the owner's answer.</param>
/// <param name="Urgent">How many of them speak of a danger.</param>
public sealed record MessagesSummary(bool? On, int Waiting, int Urgent, int Total);

/// <param name="Id">Chosen by the caller for this message. The same one again sends nothing twice.</param>
public sealed record MessageInput(Guid Id, string Text);
