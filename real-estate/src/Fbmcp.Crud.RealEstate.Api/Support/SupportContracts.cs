// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers about the support, which an owner lets look at houses for a short time.

/// <param name="HouseIds">All with the same owners.</param>
/// <param name="Hours">How long they may look, from now on: 1, 24 or 72.</param>
public sealed record AllowSupportInput(IReadOnlyList<Guid> HouseIds, int Hours);

/// <param name="Code">To tell the support. It is shown only now.</param>
public sealed record SupportAllowedDto(SupportVisitDto Visit, string Code);

/// <param name="Ownership">The group of owners whose houses they are; null: the user's alone.</param>
/// <param name="EndedAt">When an owner ended it before its time.</param>
/// <param name="Looks">Every time they looked, the latest first. At most 200.</param>
public sealed record SupportVisitDto(
    Guid Id, Guid? Ownership, IReadOnlyList<Guid> HouseIds, DateTimeOffset CreatedAt, DateTimeOffset EndsAt, DateTimeOffset? EndedAt, bool CodeUsed, IReadOnlyList<SupportLookDto> Looks);

/// <param name="HouseId">Null: they used the code, and saw the names of the houses.</param>
public sealed record SupportLookDto(Guid? HouseId, DateTimeOffset At);

/// <param name="Code">As the owner told it. Spaces, dashes and small letters make no difference.</param>
public sealed record SupportCodeInput(string Code);

/// <summary>A visit that the signed-in one of the support may make now.</summary>
public sealed record OpenVisitDto(Guid Id, DateTimeOffset EndsAt, IReadOnlyList<OpenVisitHouseDto> Houses);

public sealed record OpenVisitHouseDto(Guid Id, string Name);

/// <summary>A house as the support sees it. It holds no name, contact, code, remark, message or text of anybody, and no street address.</summary>
public sealed record SupportHouseDto(
    Guid Id, string Name, string? City, string? Country, string Type, string RentalMode, int? Bedrooms, int? MaxGuests, decimal? NightlyRate, decimal? MonthlyRent,
    int? MinNights, string Currency, string? TimeZone, bool Archived, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool HasContactEmail, bool HasContactPhone,
    IReadOnlyList<SupportStayDto> Stays, SupportChannelDto? Channel, IReadOnlyList<SupportAccountDto> Accounts, IReadOnlyList<SupportMonthDto> Money,
    IReadOnlyList<SupportTaskDto> Tasks, IReadOnlyList<SupportCleaningDto> Cleanings, IReadOnlyList<SupportReviewDto> Reviews);

/// <param name="Amount">For a tenancy, the rent of a month.</param>
public sealed record SupportStayDto(
    StayKind Kind, DateOnly From, DateOnly? To, string? Status, string? Platform, decimal Amount, decimal? Fees, bool FromPlatform, DateTimeOffset UpdatedAt);

/// <param name="Known">The channel manager knows the house.</param>
/// <param name="Waiting">How many changes wait to be sent.</param>
public sealed record SupportChannelDto(
    string State, bool Known, DateTimeOffset? LiveAt, bool NightsHeld, int Waiting, DateTimeOffset? LastSentAt, DateTimeOffset? LastReceivedAt, string? SendError, string? ReceiveError,
    int Attempts, DateTimeOffset? RetryAt);

public sealed record SupportAccountDto(string Platform, bool Active, bool WrongAmount, DateTimeOffset? ImportedAt, DateTimeOffset SeenAt, string? Error);

public sealed record SupportMonthDto(DateOnly Month, decimal Income, decimal Expenses);

public sealed record SupportTaskDto(string Category, string Priority, DateOnly DueDate, string Status, DateOnly? CompletedOn);

public sealed record SupportCleaningDto(DateOnly LeavesOn, string State, DateTimeOffset? DoneAt);

public sealed record SupportReviewDto(string Platform, decimal? Score, DateTimeOffset WrittenAt, bool Replied, string ReplyState, string? ReplyError);
