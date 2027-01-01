// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Messages;

// What fbmcp-messages reads and sends. The portal does not call these, so they are not in the OpenAPI document.

/// <summary>A conversation that changed.</summary>
/// <param name="Version">Give it back once the conversation is read: a later change has a higher one.</param>
/// <param name="Gone">Its house was deleted: delete the conversation too.</param>
public sealed record ThreadNews(string Id, long Version, bool Gone, string? OwnerId, Guid HouseId);

/// <param name="Ok">False: it could not be read. It is named again later.</param>
public sealed record ThreadTaken(long Version, bool Ok);

public sealed record ThreadDto(string Id, string? GuestName, string Platform, bool Closed);

public enum MessageFrom
{
    Guest,
    Owner,
    Platform,
}

/// <summary>What a guest asks for before booking.</summary>
public sealed record InquiryDto(DateOnly? CheckIn, DateOnly? CheckOut, int? Guests);

public sealed record ThreadMessageDto(string Id, MessageFrom From, string? Text, DateTimeOffset At, IReadOnlyList<string> Files, InquiryDto? Inquiry);

/// <param name="Messages">The newest first.</param>
public sealed record ThreadPage(IReadOnlyList<ThreadMessageDto> Messages, bool More);

/// <summary>What a conversation is about, as it is now.</summary>
/// <param name="Booking">Null: a question before booking, or the booking has not arrived yet.</param>
public sealed record ThreadStayDto(string ThreadId, Guid HouseId, string HouseName, ThreadBookingDto? Booking);

public sealed record ThreadBookingDto(Guid Id, string GuestName, DateOnly CheckIn, DateOnly CheckOut, BookingStatus Status);

/// <summary>What an answer to the guest of a conversation may be based on.</summary>
/// <param name="Booked">They have a confirmed stay that is not over. Only then the facts for booked guests are among the facts.</param>
/// <param name="Today">At the house.</param>
/// <param name="Stay">Null: there is no booking, or it is not known yet.</param>
public sealed record ThreadHouseDto(bool Booked, DateOnly Today, ThreadHouseStay? Stay, IReadOnlyList<ThreadFact> Facts);

public sealed record ThreadHouseStay(DateOnly CheckIn, DateOnly CheckOut, int? Guests, BookingStatus Status);

public sealed record ThreadFact(string Text, string? Question, string? Caveat);

/// <param name="On">Whether this installation reads guests' messages.</param>
public sealed record MessagesStatusDto(bool On);

public sealed record WriteInput(string Text);

public enum WriteOutcome
{
    Sent,

    /// <summary>It certainly did not go out.</summary>
    NotSent,

    /// <summary>No clear answer: it may have arrived.</summary>
    Unknown,
}

/// <param name="MessageId">The channel manager's id of the sent message, when it told one.</param>
public sealed record WriteResult(WriteOutcome Outcome, string? MessageId, string? Error);
