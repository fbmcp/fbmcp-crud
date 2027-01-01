// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api.Reviews;

/// <summary>Which reviews wait for the owner.</summary>
internal static class ReviewStates
{
    /// <summary>How long an old danger is still brought up.</summary>
    public static readonly TimeSpan UrgentFor = TimeSpan.FromDays(30);

    public static IQueryable<Review> OpenUrgent(this IQueryable<Review> q, DateTimeOffset now)
    {
        DateTimeOffset since = now - UrgentFor;
        return q.Where(r => r.Urgent && !r.Hidden && r.UrgentSeenAt == null && r.WrittenAt >= since);
    }

    /// <summary>Those whose reply waits to be read and can still be posted.</summary>
    public static IQueryable<Review> ReplyReady(this IQueryable<Review> q, DateTimeOffset now) =>
        q.Where(r => r.ReplyState == ReplyState.Ready && !r.Replied && !r.Hidden && (r.AnswerBy == null || r.AnswerBy > now));
}
