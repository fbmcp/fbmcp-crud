// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>A part of a list, and how many the whole list has: a reader always sees when there is more.</summary>
public sealed record PageOf<T>(IReadOnlyList<T> Items, int Total);

/// <summary>Reads a list a page at a time.</summary>
internal static class Paging
{
    public const int DefaultSize = 100;
    public const int MaxSize = 500;
    private const int MaxPage = 1_000_000;

    public static Checks Check(int? page, int? pageSize) => new Checks()
        .Range("page", page, 1, MaxPage)
        .Range("pageSize", pageSize, 1, MaxSize);

    /// <summary>The order must end in the id, so that no row is on two pages or on none.</summary>
    public static async Task<(List<T> Rows, int Total)> PageAsync<T>(this IOrderedQueryable<T> q, int? page, int? pageSize, CancellationToken ct)
    {
        int size = pageSize ?? DefaultSize;
        int skip = ((page ?? 1) - 1) * size;
        List<T> rows = await q.Skip(skip).Take(size).ToListAsync(ct);
        bool all = rows.Count < size && (rows.Count > 0 || skip == 0);
        return (rows, all ? skip + rows.Count : await q.CountAsync(ct));
    }
}
