// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <param name="Quote">The guest's words; absent when the owner added the subject.</param>
public sealed record ReviewTopicDto(string Topic, bool Good, string? Quote);

/// <param name="Text">The reply while it is not posted yet.</param>
/// <param name="English">The text in English; absent while it is not translated, and when it is in English.</param>
/// <param name="Edited">The owner wrote or changed it.</param>
/// <param name="Outdated">The guest changed the review after that.</param>
/// <param name="Error">Why the last try to post it failed.</param>
/// <param name="At">When it was approved here.</param>
/// <param name="CanPost">The platform still takes a reply.</param>
public sealed record ReviewReplyDto(
    ReplyState State, string? Text, string? English, bool Edited, bool Outdated, string? Error, DateTimeOffset? At, bool CanPost);

/// <param name="CheckIn">Of the stay, when it is known.</param>
/// <param name="Text">Absent when the guest gave only a score, or the review is still hidden.</param>
/// <param name="English">The text in English; absent when it is in English or not translated.</param>
/// <param name="Score">Out of 10.</param>
/// <param name="Scores">The platform's scores by subject, out of 10.</param>
/// <param name="Hidden">Airbnb shows it once the owner reviewed the guest too.</param>
/// <param name="Sorted">Its subjects were looked for. No subjects then means that it names none.</param>
/// <param name="Urgent">It tells of a danger that the owner has not dealt with.</param>
public sealed record ReviewDto(
    string Id, Guid HouseId, string HouseName, DateOnly? CheckIn, DateOnly? CheckOut, string Platform, string? GuestName,
    string? Text, string? English, string? Language, decimal? Score, IReadOnlyDictionary<string, decimal> Scores,
    bool Hidden, DateTimeOffset WrittenAt, bool Sorted, bool Urgent, IReadOnlyList<ReviewTopicDto> Topics, ReviewReplyDto Reply);

/// <param name="Score">The mean of the reviews' scores, out of 10.</param>
public sealed record ReviewPlatformDto(string Platform, int Count, decimal? Score);

/// <param name="HouseId">Absent: of all houses together, which then has no label.</param>
/// <param name="Praise">Reviews that praise it.</param>
/// <param name="Complaints">Reviews that complain about it, since the last task for it was done.</param>
/// <param name="HasTask">A task for it is open.</param>
public sealed record ReviewTopicCountDto(
    Guid? HouseId, string? HouseName, string Topic, int Praise, int Complaints, ReviewLabel Label, bool HasTask);

/// <summary>The last 12 months. Hidden reviews are not in it.</summary>
/// <param name="Available">This installation reads reviews.</param>
/// <param name="Unsorted">Reviews with a text whose subjects are still being looked for, so the figures will still change.</param>
/// <param name="Urgent">Reviews that tell of a danger the owner has not dealt with.</param>
/// <param name="RepliesReady">Replies that wait to be read and posted.</param>
/// <param name="Topics">The most complaints first.</param>
/// <param name="Problems">What keeps coming up, house by house, the most complaints first.</param>
public sealed record ReviewSummary(
    bool Available, int Count, int Unsorted, int Urgent, int RepliesReady, IReadOnlyList<ReviewPlatformDto> Platforms,
    IReadOnlyList<ReviewTopicCountDto> Topics, IReadOnlyList<ReviewTopicCountDto> Problems);

public sealed record ReviewTopicInput(string Topic, bool Good);

/// <param name="Topics">All subjects of the review: what is not here is taken off.</param>
public sealed record ReviewTopicsInput(IReadOnlyList<ReviewTopicInput> Topics);

public sealed record ReviewReplyInput(string Text);
