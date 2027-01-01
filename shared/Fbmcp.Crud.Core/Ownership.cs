// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Crud.Core;

/// <summary>The signed-in user on whose behalf something is done.</summary>
/// <param name="Id">Their Keycloak subject. Everything they own carries it.</param>
public sealed record Caller(string Id);

/// <summary>A record that belongs to one user, or to several together.</summary>
public interface IOwned
{
    /// <summary>The Keycloak subject of the user, or the id under which several users own together.</summary>
    string OwnerId { get; }
}

/// <summary>Whose records are whose. This is the only place that compares an owner.</summary>
public static class Ownership
{
    /// <summary>Those that belong to <paramref name="owner"/>.</summary>
    public static IQueryable<T> OwnedBy<T>(this IQueryable<T> records, string owner)
        where T : class, IOwned
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        return records.Where(r => r.OwnerId == owner);
    }

    /// <summary>Those that belong to <paramref name="owner"/>, or to one of <paramref name="together"/>: the owners who are several people.</summary>
    public static IQueryable<T> OwnedBy<T>(this IQueryable<T> records, string owner, IQueryable<string> together)
        where T : class, IOwned
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        return records.Where(r => r.OwnerId == owner || together.Contains(r.OwnerId));
    }

    /// <summary>The same, where the owners who are several people are known already.</summary>
    public static IQueryable<T> OwnedBy<T>(this IQueryable<T> records, string owner, IReadOnlyCollection<string> together)
        where T : class, IOwned
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        return records.Where(r => r.OwnerId == owner || together.Contains(r.OwnerId));
    }

    /// <summary>Those whose owner has none of <paramref name="others"/>.</summary>
    public static IQueryable<T> WhoseOwnerHasNone<T>(this IQueryable<T> records, IQueryable<T> others)
        where T : class, IOwned => records.Where(r => !others.Any(o => o.OwnerId == r.OwnerId));

    /// <summary>Whether the record belongs to <paramref name="owner"/>.</summary>
    public static bool IsOwnedBy(this IOwned record, string owner)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrEmpty(owner);
        return record.OwnerId == owner;
    }

    /// <summary>The records of these owners. Used only with owners that belong to the caller, or for the worker.</summary>
    public static IQueryable<T> OwnedByAny<T>(this IQueryable<T> records, IQueryable<string> owners) where T : class, IOwned =>
        records.Where(r => owners.Contains(r.OwnerId));
}
