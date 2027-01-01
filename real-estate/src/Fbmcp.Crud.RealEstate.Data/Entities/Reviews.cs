// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// The owner's reply to a review. None: there is none yet; Ready: a text waits for the owner; Sending: it is on its way;
/// Sent: the platform has it but does not show it yet; Posted: it is under the review; Discarded: the owner wants none.
/// </summary>
public enum ReplyState { None, Ready, Sending, Sent, Posted, Discarded }

/// <summary>
/// What a guest wrote about a stay at a platform. The platform's words change only when the platform changes them; what
/// it says is about (<see cref="Mentions"/>) and the reply are kept here.
/// </summary>
public sealed class Review
{
    /// <summary>The channel manager's id of the review.</summary>
    public string Id { get; set; } = "";

    public Guid HouseId { get; set; }
    public House? House { get; set; }
    public Guid? BookingId { get; set; }

    /// <summary>The platform's name, such as Airbnb.</summary>
    public string Platform { get; set; } = "";

    public Sealed? GuestName { get; set; }

    /// <summary>Null: the guest gave only a score, or the review is still <see cref="Hidden"/>.</summary>
    public Sealed? Text { get; set; }

    /// <summary>Counts the texts it had, so nothing that was worked out from an old one is saved with a new one.</summary>
    public int TextVersion { get; set; }

    /// <summary>Out of 10.</summary>
    public decimal? Score { get; set; }

    /// <summary>The platform's scores by subject, as JSON.</summary>
    public string Scores { get; set; } = "{}";

    /// <summary>The labels the guest picked at Airbnb.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Airbnb shows it only once the owner reviewed the guest too. Until then nothing of it is kept here.</summary>
    public bool Hidden { get; set; }

    /// <summary>Its guest was deleted, so the score stays and the words are gone. The database lets none in again.</summary>
    public bool Forgotten { get; set; }

    /// <summary>The platform has a reply of the owner, from here or from anywhere else.</summary>
    public bool Replied { get; set; }

    public DateTimeOffset WrittenAt { get; set; }

    /// <summary>Until when it can be answered, when the platform says so.</summary>
    public DateTimeOffset? AnswerBy { get; set; }

    /// <summary>When its subjects were found; null: not yet.</summary>
    public DateTimeOffset? SortedAt { get; set; }

    /// <summary>The owner corrected the subjects, so they stay.</summary>
    public bool SortedByOwner { get; set; }

    /// <summary>The two letters of the language it is in.</summary>
    public string? Language { get; set; }

    /// <summary>It tells of something that can hurt people.</summary>
    public bool Urgent { get; set; }

    /// <summary>The owner has dealt with what was urgent.</summary>
    public DateTimeOffset? UrgentSeenAt { get; set; }

    /// <summary>The text in English; null: it is in English, or not translated.</summary>
    public Sealed? English { get; set; }

    public ReplyState ReplyState { get; set; }

    /// <summary>The reply. It is kept only until the platform shows it or the owner discards it.</summary>
    public Sealed? Reply { get; set; }

    /// <summary>The reply in English; null: it is in English, or not translated yet.</summary>
    public Sealed? ReplyEnglish { get; set; }

    /// <summary>The owner wrote or changed it, so no other text replaces it.</summary>
    public bool ReplyEdited { get; set; }

    /// <summary>The guest changed the review after the owner worked on the reply.</summary>
    public bool ReplyOutdated { get; set; }

    /// <summary>Who approved it, and when it went out.</summary>
    public string? ReplyBy { get; set; }

    public DateTimeOffset? ReplyAt { get; set; }
    public string? ReplyError { get; set; }

    /// <summary>One worker works on it until then; null: none does.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>Failed tries of the work that is next, and when to try again.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset? RetryAt { get; set; }

    public List<ReviewMention> Mentions { get; } = [];
}

/// <summary>One subject a review praises or complains about.</summary>
public sealed class ReviewMention
{
    public string ReviewId { get; set; } = "";
    public Review? Review { get; set; }

    /// <summary>Such as wifi. In small letters.</summary>
    public string Topic { get; set; } = "";

    public bool Good { get; set; }

    /// <summary>The guest's own words; null: the owner added the subject.</summary>
    public Sealed? Quote { get; set; }
}
