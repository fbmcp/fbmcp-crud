// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.ComponentModel;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>What a user can want to do with a house or with what is kept about it.</summary>
internal enum HouseAction
{
    ReadHouse,
    ChangeHouse,

    /// <summary>Only whoever manages it, when several people own it.</summary>
    DeleteHouse,

    /// <summary>Say who owns it too. Only whoever manages it.</summary>
    ShareHouse,

    /// <summary>Bookings and tenancies, and when guests come and go.</summary>
    ReadStays,
    ChangeStays,

    /// <summary>Who a guest or a tenant is: how to reach them, and their other stays.</summary>
    ReadPeople,
    ChangePeople,
    ReadTasks,
    ChangeTasks,
    ReadMoney,
    ChangeMoney,
    ReadPrices,
    ChangePrices,
    ReadFacts,
    ChangeFacts,
    ReadChannel,
    ChangeChannel,
    ReadReviews,
    ChangeReviews,
    ReadMessages,
    WriteMessages,
    ReadCleanings,
    ChangeCleanings,
    ReadCodes,
    ChangeCodes,

    /// <summary>Who helps at the house, and what they may do there.</summary>
    ReadTeam,
    ChangeTeam,

    /// <summary>Let the support look at it for a short time.</summary>
    AllowSupport,
}

/// <summary>
/// Who may do what with which house. Every use case that acts for an owner asks here, and nowhere else is it decided. Each
/// action is for its owners alone, who have the same rights, except that one of them manages it. What others may do at a house is in
/// <see cref="TeamAccess"/>. A house that the caller may not see looks like one that does not exist.
/// </summary>
internal sealed class HouseAccess(RealEstateDbContext db)
{
    /// <summary>The houses with which <paramref name="caller"/> may do <paramref name="action"/>.</summary>
    public IQueryable<House> Houses(Caller caller, HouseAction action) =>
        Enum.IsDefined(action) ? db.Houses.OwnedBy(caller.Id, db.OwnersWith(caller, managing: action is HouseAction.DeleteHouse or HouseAction.ShareHouse)) : throw new InvalidEnumArgumentException(nameof(action), (int)action, typeof(HouseAction));

    /// <summary>Whether <paramref name="caller"/> may do <paramref name="action"/> with the house <paramref name="id"/>.</summary>
    public Task<bool> MayAsync(Caller caller, Guid id, HouseAction action, CancellationToken ct) =>
        Houses(caller, action).AnyAsync(h => h.Id == id, ct);

    /// <summary>The house <paramref name="id"/>, when <paramref name="caller"/> may do <paramref name="action"/> with it.</summary>
    public Task<House?> FindAsync(Caller caller, Guid id, HouseAction action, CancellationToken ct) =>
        Houses(caller, action).FirstOrDefaultAsync(h => h.Id == id, ct);
}
