// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// For whom a user acts besides themselves. A house belongs to one user, or to an id under which several own together, so a
/// user's own id says who did something and never alone whose a house is.
/// </summary>
internal static class CoOwnership
{
    /// <summary>The ids under which the user owns together with others.</summary>
    /// <param name="managing">Only those that they manage.</param>
    public static IQueryable<string> OwnersWith(this RealEstateDbContext db, Caller caller, bool managing = false) =>
        db.CoOwners.Where(c => c.UserId == caller.Id && (!managing || c.Manages)).Select(c => c.OwnerId);

    /// <summary>The same ids, each with whether the user manages it.</summary>
    public static Task<Dictionary<string, bool>> OwnershipsAsync(this RealEstateDbContext db, Caller caller, CancellationToken ct) =>
        db.CoOwners.Where(c => c.UserId == caller.Id).ToDictionaryAsync(c => c.OwnerId, c => c.Manages, StringComparer.Ordinal, ct);

    /// <summary>The owner of a house that the caller has already been allowed to use. It changes only while the house's calendar is held.</summary>
    public static Task<string> OwnerOfAsync(this RealEstateDbContext db, Guid house, CancellationToken ct) =>
        db.Houses.Where(h => h.Id == house).Select(h => h.OwnerId).SingleAsync(ct);

    /// <summary>The id as the API shows it; null: the record is the caller's alone.</summary>
    public static Guid? Ownership(this IOwned record, Caller caller) => record.IsOwnedBy(caller.Id) ? null : Guid.Parse(record.OwnerId);
}
