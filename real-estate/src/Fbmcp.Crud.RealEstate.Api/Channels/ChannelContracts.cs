// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

/// <param name="Available">Whether this installation has a channel manager. Without one no house can be connected.</param>
/// <param name="State">Open: the platforms may sell the house. Closed: it was taken off them. Null: it was never on them.</param>
/// <param name="Ready">Whether an account can be linked now.</param>
/// <param name="Live">Whether its free nights are open there.</param>
/// <param name="Waiting">Whether something still has to be sent.</param>
/// <param name="LastSentAt">When free nights or prices were last sent.</param>
/// <param name="LastReceivedAt">When a booking last came in.</param>
/// <param name="LastCheckedAt">When bookings were last asked for, with or without any.</param>
/// <param name="Error">What went wrong last and still has to be tried again.</param>
/// <param name="Missing">The details the platforms need and the house does not have.</param>
public sealed record ChannelStatusDto(
    bool Available,
    ChannelLinkState? State,
    bool Ready,
    bool Live,
    bool Waiting,
    DateTimeOffset? LastSentAt,
    DateTimeOffset? LastReceivedAt,
    DateTimeOffset? LastCheckedAt,
    string? Error,
    IReadOnlyList<ChannelMissingDto> Missing,
    IReadOnlyList<ChannelAccountDto> Accounts,
    IReadOnlyList<ChannelRequestDto> Requests);

public sealed record ChannelMissingDto(string Field, string Text);

/// <summary>
/// Off: linked, but not switched on. WrongAmount: it must give the payout, or the income is wrong. Reading: the bookings
/// it already had are on their way. Selling: it sells the house.
/// </summary>
public enum ChannelAccountState { Off, WrongAmount, Reading, Selling }

public sealed record ChannelAccountDto(string Id, string Platform, ChannelAccountState State, string? Error);

/// <param name="CheckIn">The nights asked for; null: they could not be read.</param>
/// <param name="Amount">What the owner would get; null: not said.</param>
/// <param name="AnswerBy">When the platform stops waiting; null: it does not say.</param>
/// <param name="Clash">Why it cannot be accepted: what holds these nights here.</param>
public sealed record ChannelRequestDto(
    string Id,
    ChannelRequestKind Kind,
    string GuestName,
    DateOnly? CheckIn,
    DateOnly? CheckOut,
    int? Guests,
    decimal? Amount,
    string? Currency,
    DateTimeOffset? AnswerBy,
    string? Clash);

public enum DeclineReason { DatesNotAvailable, NotAGoodFit, WaitingForBetterReservation, NotComfortable }

/// <param name="Reason">Why not, for a request to book. The platform is told; absent: not comfortable with it.</param>
/// <param name="Message">What the guest reads with a no.</param>
public sealed record ChannelAnswerInput(bool Accept, DeclineReason? Reason = null, string? Message = null);

/// <param name="Url">Opens once, within 15 minutes.</param>
public sealed record ChannelPageDto(Uri Url);
