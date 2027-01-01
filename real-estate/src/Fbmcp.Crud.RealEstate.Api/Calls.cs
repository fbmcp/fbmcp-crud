// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Collections.Frozen;
using Fbmcp.Auth;
using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// The permission of each call of <c>/api/v1</c>, by operation id. Those of the records see only the signed-in user's houses.
/// A call that is not listed is refused to everyone.
/// </summary>
internal static class Calls
{
    private static readonly string[] Records =
    [
        "listHouses", "createHouse", "getHouse", "updateHouse", "deleteHouse",
        "listBookings", "createBooking", "updateBooking", "deleteBooking", "getBookingContact", "setBookingSamePerson",
        "setBookingOtherPerson",
        "listTenancies", "createTenancy", "updateTenancy", "deleteTenancy", "payRent", "getTenancyContact",
        "setTenancySamePerson", "setTenancyOtherPerson", "listAllTenancies",
        "listPrices", "setPrices",
        "listMaintenance", "createMaintenance", "updateMaintenance", "deleteMaintenance", "listAllMaintenance",
        "listTaskNotes", "addTaskNote",
        "listLedger", "createLedgerEntry", "updateLedgerEntry", "deleteLedgerEntry", "listAllLedger",
        "listFacts", "createFact", "updateFact", "deleteFact",
        "getPortfolioSummary", "getHouseSummary", "getCalendar", "listPeople", "getMoney",
        "getChannel", "openChannel", "closeChannel", "linkChannelAccount", "checkChannel", "answerChannelRequest",
        "listReviews", "getReviewSummary", "setReviewTopics", "markReviewSeen", "saveReviewReply", "discardReviewReply",
        "postReviewReply",
        "getTeam", "removeTeamPerson", "cancelInvitation", "acceptInvitation", "listCodeViews",
        "listSupportVisits", "endSupportVisit",
        "getGuestCopy", "deleteGuest", "getTenantCopy", "deleteTenant", KeepingPeriodEndpoints.Call,
        "listCodes", "createCode", "updateCode", "deleteCode", "listCleanings", "setCleaningDone",
        // What may be done at a house of someone else, its owner decides: see TeamAccess.
        "listAssignedHouses", "listAssignedCleanings", "setAssignedCleaningDone", "reportProblem", "listNotices", "markNoticesSeen",
        "listAssignedStays", "getAssignedContact", "listAssignedCodes", "viewAssignedCode",
        "listAssignedTasks", "addAssignedTask", "finishAssignedTask", "listAssignedTaskNotes", "addAssignedTaskNote",
        // Only fbmcp-messages makes these, with the token of the owner it works for.
        "getMessagesStatus", "getMessagesOwners", "getMessagesStays", "checkMessageThreads", "writeThreadMessage", "getThreadFile",
    ];

    /// <summary>They give others a way to the houses, so they need a sign-in that is not long ago.</summary>
    private static readonly string[] Sharing = ["inviteToTeam", "updateTeamPerson", "removeCoOwner", "allowSupport"];

    /// <summary>A look at the houses of an owner who told the support a code. The database decides at which, and until when.</summary>
    private static readonly string[] Support = ["listOpenSupportVisits", "openSupportVisit", "getSupportHouse"];

    /// <summary>What counts for the whole installation: admins only.</summary>
    private static readonly string[] Installation = ["getReviewAi", "saveReviewAi"];

    /// <summary>A copy of everything a user has. It needs a sign-in that is not long ago.</summary>
    private static readonly string[] Own = [OwnDataEndpoints.Call];

    public static readonly FrozenDictionary<string, string> ByOperation =
        Records.Select(id => (id, Permissions.RecordsUse)).Concat(Sharing.Select(id => (id, Permissions.RecordsShare)))
            .Concat(Support.Select(id => (id, Permissions.SupportUse)))
            .Concat(Own.Select(id => (id, Permissions.AccountManage)))
            .Concat(Installation.Select(id => (id, Permissions.AiManage)))
            .ToFrozenDictionary(c => c.id, c => c.Item2, StringComparer.Ordinal);
}
