// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json.Nodes;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Keys;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

/// <summary>
/// What goes into the copy that users get of everything about them. Owners get all records of their houses. People who help
/// an owner get what is about themselves, and nothing about the owner's guests.
/// </summary>
internal static class HousesOwnData
{
    private const string Queue = "Work that waits to be sent, which is gone within minutes.";
    private const string Installation = "It is about the whole installation and nobody in particular.";

    public static OwnData<RealEstateDbContext> All { get; } = new OwnData<RealEstateDbContext>()
        .Name("HouseId", "house", async (db, ct) => await db.Houses.AsNoTracking().ToDictionaryAsync(h => h.Id.ToString(), h => h.Name, ct))
        .People([nameof(CoOwner.UserId), nameof(MaintenanceTask.CreatedBy), nameof(TaskNote.AuthorId), nameof(Cleaning.DoneBy), nameof(Review.ReplyBy), nameof(Invitation.InvitedBy), nameof(SupportVisit.AllowedBy)], PeopleAsync)
        .Table<House>("Houses")
        .Table<Booking>("Bookings", ["PersonId", "RevisionId", "RevisionAt"])
        .Table<Tenancy>("Tenancies", ["PersonId"])
        .Table<NightPrice>("Prices")
        .Table<LedgerEntry>("Income and expenses")
        .Table<MaintenanceTask>("Maintenance", ["FollowUp"])
        .Table<TaskNote>("Remarks on maintenance")
        .Table<HouseFact>("Good to know")
        .Table<HouseCode>("Codes")
        .Table<CodeView>("Who looked at a code")
        .Table<Cleaning>("Cleanings", ["RemindedFor"])
        .Table<Review>("Reviews", ["ClaimedUntil", "Attempts", "RetryAt", "TextVersion"])
        .Table<ReviewMention>("Topics in reviews")
        .Table<ChannelRequest>("Requests of guests")
        .Table<ChannelLink>("Booking platforms",
        [
            "RoomTypeId", "RatePlanId", "DetailsChanged", "NightsHeld", "Grouped", "NextFullAt", "ClaimedUntil", "BookingsAskedAt", "AccountsNextAt", "AccountsUntil",
            "NightCalls", "PriceCalls", "NightsBlockedUntil", "PricesBlockedUntil", "ReviewsOn", "ReviewsNextAt", "MessagesNextAt", "SendError", "ReceiveError", "Attempts", "RetryAt",
        ])
        .Table<ChannelAccount>("Accounts at booking platforms")
        .Table<TeamPerson>("People who help")
        .Table<HouseMember>("Houses they help with")
        .Table<Invitation>("Invitations", ["TokenHash"])
        .Table<CoOwner>("People who own houses with you")
        .Table<SupportVisit>("When the support was allowed to look", ["CodeHash", "StaffId"])
        .Table<SupportLook>("Each look of the support")
        .Without<SupportVisitHouse>("The houses of a visit of the support, which lasts a few days at most.")
        .Without<EndedOwner>("Only about accounts that were deleted.")
        .Without<InvitationHouse>("The houses of an invitation that is open for a few days at most.")
        .Without<Person>("Only links the stays of one guest, which are all in the copy.")
        .Without<PersonMark>("Made from the names, phones and emails of the stays, which are all in the copy.")
        .Without<MessageThread>("Says only that there is a conversation. The conversations come from the service that keeps them.")
        .Without<ChannelOwner>("A number at the channel manager for all houses of an owner.")
        .Without<ChannelChange>(Queue)
        .Without<ChannelLeftover>("Ids at the channel manager that wait to be removed there.")
        .Without<CleaningWish>(Queue)
        .Without<Notice>("Each belongs to someone who helps, and is in their own copy.")
        .Without<ChannelProgress>(Installation)
        .Without<ChannelBudget>(Installation)
        .Without<AiChoice>(Installation);

    /// <summary>The email addresses of everyone that the user owns houses with, and of everyone who helps there.</summary>
    private static async Task<Dictionary<string, string>> PeopleAsync(RealEstateDbContext db, CancellationToken ct)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (TeamPerson p in await db.TeamPeople.AsNoTracking().ToListAsync(ct))
        {
            known[p.UserId] = p.Email.Text;
        }
        foreach (CoOwner c in await db.CoOwners.AsNoTracking().ToListAsync(ct))
        {
            known[c.UserId] = c.Email.Text;
        }
        return known;
    }

    /// <summary>What a user did at houses of someone else. The database gives their account nothing that is about another helper.</summary>
    public static async Task OfOthersAsync(IServiceProvider services, string user, OwnRows to)
    {
        ArgumentNullException.ThrowIfNull(to);
        TeamDbContext db = services.GetRequiredService<TeamDbContext>();
        List<TeamMember> mine = await db.Members.AsNoTracking().Where(m => m.UserId == user).ToListAsync(to.Stop);
        if (mine.Count == 0)
        {
            return;
        }
        OwnerKeys keys = services.GetRequiredService<OwnerKeys>();
        foreach (string owner in mine.Select(m => m.OwnerId).Distinct(StringComparer.Ordinal))
        {
            await keys.PrepareAsync(owner, to.Stop);
        }
        Dictionary<Guid, string> houses = await db.Houses.AsNoTracking().ToDictionaryAsync(h => h.Id, h => h.Name, to.Stop);
        foreach (TeamMember m in mine)
        {
            await to.AddAsync("Houses you help with", new JsonObject
            {
                ["house"] = houses.GetValueOrDefault(m.HouseId),
                ["role"] = m.Role.ToString(),
                ["seesContacts"] = m.SeesContacts,
                ["seesCodes"] = m.SeesCodes,
            });
        }
        foreach (TeamCleaning c in await db.Cleanings.AsNoTracking().Where(c => c.DoneBy == user).OrderBy(c => c.DoneAt).ToListAsync(to.Stop))
        {
            await to.AddAsync("Cleanings you did", new JsonObject { ["house"] = houses.GetValueOrDefault(c.HouseId), ["day"] = c.LeavesOn.ToString("O", CultureInfo.InvariantCulture), ["doneAt"] = c.DoneAt });
        }
        foreach (TeamTask t in await db.Tasks.AsNoTracking().Where(t => t.CreatedBy == user).OrderBy(t => t.CreatedAt).ToListAsync(to.Stop))
        {
            await to.AddAsync("Maintenance you added", new JsonObject
            {
                ["house"] = houses.GetValueOrDefault(t.HouseId),
                ["title"] = t.Title.Text,
                ["notes"] = t.Notes?.Text,
                ["createdAt"] = t.CreatedAt,
            });
        }
        foreach (TeamTaskNote n in await db.TaskNotes.AsNoTracking().Where(n => n.AuthorId == user).OrderBy(n => n.WrittenAt).ToListAsync(to.Stop))
        {
            await to.AddAsync("Remarks you wrote", new JsonObject { ["house"] = houses.GetValueOrDefault(n.HouseId), ["text"] = n.Text.Text, ["writtenAt"] = n.WrittenAt });
        }
        foreach (TeamCodeView v in await db.CodeViews.AsNoTracking().Where(v => v.UserId == user).OrderBy(v => v.At).ToListAsync(to.Stop))
        {
            await to.AddAsync("Codes you looked at", new JsonObject { ["house"] = houses.GetValueOrDefault(v.HouseId), ["at"] = v.At });
        }
        foreach (TeamNotice n in await db.Notices.AsNoTracking().Where(n => n.UserId == user).OrderBy(n => n.CreatedAt).ToListAsync(to.Stop))
        {
            await to.AddAsync("Messages to you", new JsonObject { ["house"] = houses.GetValueOrDefault(n.HouseId), ["kind"] = n.Kind.ToString(), ["day"] = n.LeavesOn.ToString("O", CultureInfo.InvariantCulture), ["createdAt"] = n.CreatedAt, ["seenAt"] = n.SeenAt });
        }
    }
}
