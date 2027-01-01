// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What the API reads and answers. Requests are full replacements: PUT sends every field, as POST does.

/// <param name="Text">The fact, or the answer to the question.</param>
/// <param name="Caveat">What to watch out for, or when it does not hold.</param>
/// <param name="Audience">Who may be told: only guests with a confirmed booking and tenants, or anyone.</param>
public sealed record FactInput(string Text, string? Question, string? Caveat, string? Topic, FactAudience Audience);

public sealed record FactDto(
    Guid Id,
    Guid HouseId,
    string Text,
    string? Question,
    string? Caveat,
    string? Topic,
    FactAudience Audience,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>All that the owner wrote about a house for guests and tenants, the oldest first.</summary>
/// <param name="Used">The characters of all entries together: texts, questions, caveats and topics.</param>
/// <param name="Limit">The most they may have together.</param>
public sealed record HouseFacts(IReadOnlyList<FactDto> Items, int Used, int Limit);

internal static class FactMapping
{
    public static FactDto Dto(this HouseFact f) => new(
        f.Id, f.HouseId, f.Text.Text, f.Question?.Text, f.Caveat?.Text, f.Topic?.Text, f.Audience, f.CreatedAt, f.UpdatedAt);
}
