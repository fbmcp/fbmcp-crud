// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>What the guests of a house say about one subject, in the last 12 months.</summary>
public enum ReviewLabel
{
    /// <summary>Too few to say anything.</summary>
    None,
    GoesWell,
    GoesWrong,
    KeepsComingUp,
}

/// <param name="Praise">Reviews that praise it.</param>
/// <param name="Complaints">Reviews that complain about it, since the last task for it was done.</param>
/// <param name="HasTask">A task for it is open.</param>
internal sealed record TopicCount(Guid HouseId, string Topic, int Praise, int Complaints, ReviewLabel Label, bool HasTask);

internal sealed record CountedMention(Guid HouseId, string ReviewId, string Topic, bool Good, DateTimeOffset WrittenAt);

/// <summary>The subjects, and the counting. The model only reads single reviews; every figure is counted here.</summary>
internal static class ReviewTopics
{
    public const string Safety = "safety";
    public const string Other = "other";
    public const int MaxLength = 40;
    public const int Months = 12;

    /// <summary>From this many reviews on it is no accident.</summary>
    public const int Repeats = 3;

    public const double MostlyGood = 0.8;

    public static readonly IReadOnlyList<string> Known =
    [
        "cleanliness", "location", "check-in", "host", "wifi", "noise", "beds", "kitchen", "bathroom", "hot water",
        "heating and cooling", "parking", "value", "not as described", Safety, "appliances", "space",
    ];

    public static ReviewLabel Label(int praise, int complaints) =>
        complaints >= Repeats ? ReviewLabel.KeepsComingUp
        : praise >= Repeats && praise >= MostlyGood * (praise + complaints) ? ReviewLabel.GoesWell
        : complaints > 0 ? ReviewLabel.GoesWrong
        : ReviewLabel.None;

    /// <summary>One way of writing a subject: small letters and single spaces. Null: it is not one.</summary>
    public static string? Clean(string? topic)
    {
        string t = Plain(topic ?? "").Trim('.', ',', ' ');
        return t.Length is 0 or > MaxLength || t == Other || !t.Any(char.IsLetter) ? null : t;
    }

    /// <summary>Whether the guest really wrote it. Capitals, spaces and forms of the same letter do not matter.</summary>
    public static bool Wrote(string text, string quote) => Plain(quote) is { Length: > 0 } q && Plain(text).Contains(q, StringComparison.Ordinal);

    private static string Plain(string s) =>
        string.Join(' ', s.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// What counts in the figures: the subjects of the last 12 months, without the complaints from before a task for
    /// them was done.
    /// </summary>
    /// <param name="topic">Only this one; null: all.</param>
    public static async Task<List<CountedMention>> CountedAsync(
        this RealEstateDbContext db, IReadOnlyCollection<Guid> houses, string? topic, DateTimeOffset now, CancellationToken ct)
    {
        DateTimeOffset since = now.AddMonths(-Months);
        List<CountedMention> all = await db.ReviewMentions.AsNoTracking()
            .Where(m => houses.Contains(m.Review!.HouseId) && m.Review.WrittenAt >= since && !m.Review.Hidden && (topic == null || m.Topic == topic))
            .Select(m => new CountedMention(m.Review!.HouseId, m.ReviewId, m.Topic, m.Good, m.Review.WrittenAt)).ToListAsync(ct);
        Dictionary<(Guid, string), DateOnly> done = await db.Maintenance.AsNoTracking()
            .Where(t => houses.Contains(t.HouseId) && t.ReviewTopic != null && t.Status == MaintenanceStatus.Done && t.CompletedOn != null)
            .GroupBy(t => new { t.HouseId, t.ReviewTopic }).Select(g => new { g.Key.HouseId, g.Key.ReviewTopic, On = g.Max(t => t.CompletedOn) })
            .ToDictionaryAsync(t => (t.HouseId, t.ReviewTopic!), t => t.On!.Value, ct);
        return [.. all.Where(m => m.Good || !done.TryGetValue((m.HouseId, m.Topic), out DateOnly on) || DateOnly.FromDateTime(m.WrittenAt.UtcDateTime) > on)];
    }

    /// <summary>Counts the subjects of these houses, the most complaints first.</summary>
    public static async Task<List<TopicCount>> CountTopicsAsync(this RealEstateDbContext db, IReadOnlyCollection<Guid> houses, DateTimeOffset now, CancellationToken ct)
    {
        List<CountedMention> counted = await db.CountedAsync(houses, null, now, ct);
        var open = (await db.Maintenance.AsNoTracking()
                .Where(t => houses.Contains(t.HouseId) && t.ReviewTopic != null && (t.Status == MaintenanceStatus.Planned || t.Status == MaintenanceStatus.InProgress))
                .Select(t => new { t.HouseId, t.ReviewTopic }).ToListAsync(ct))
            .Select(t => (t.HouseId, t.ReviewTopic!)).ToHashSet();
        return [.. counted.GroupBy(m => (m.HouseId, m.Topic)).Select(g =>
            {
                int praise = g.Count(m => m.Good), complaints = g.Count(m => !m.Good);
                return new TopicCount(g.Key.HouseId, g.Key.Topic, praise, complaints, Label(praise, complaints), open.Contains(g.Key));
            })
            .OrderByDescending(t => t.Complaints).ThenByDescending(t => t.Praise).ThenBy(t => t.Topic, StringComparer.Ordinal)];
    }
}
