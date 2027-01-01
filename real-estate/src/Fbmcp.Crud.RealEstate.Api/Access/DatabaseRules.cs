// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>
/// What the three accounts of the database may do. A user's requests see and write only the rows of that user, whatever a
/// query asks for. The worker talks to the booking platforms and the language models for all owners, plans the cleanings and
/// finishes what coordinators marked done. The team's account is for the houses of someone else, and has only the columns that
/// a coordinator or a cleaner may see.
/// </summary>
internal static class DatabaseRules
{
    private const Rights NoRemoving = Rights.Read | Rights.Add | Rights.Change;
    private const Rights ReadAndChange = Rights.Read | Rights.Change;

    private const Rights ReadAndRemove = Rights.Read | Rights.Remove;

    /// <summary>The houses the signed-in user helps with.</summary>
    private const string Assigned = $"house_id IN (SELECT m.house_id FROM public.house_members m WHERE m.user_id = {RowRules.Me})";

    /// <summary>Those of them where they coordinate. Only coordinators see who the guests are, and the tasks.</summary>
    private const string Coordinated = $"house_id IN (SELECT m.house_id FROM public.house_members m WHERE m.user_id = {RowRules.Me} AND m.role = 'Coordinator')";

    public static RowRules All { get; } = new RowRules()
        .OwnersTogether("owners_of")
        .Owned("owner_keys", user: Rights.Read | Rights.Add, worker: Rights.Read | Rights.Add)
        .Owned("houses", worker: ReadAndChange)
        .Owned("bookings")
        .Owned("tenancies", worker: ReadAndChange)
        .Owned("people")
        .Owned("person_marks")
        .Owned("night_prices", worker: Rights.Read)
        .Owned("maintenance_tasks", worker: NoRemoving)
        .Owned("ledger_entries")
        .Owned("house_facts", worker: Rights.Read)
        .Owned("channel_links", user: NoRemoving, worker: ReadAndChange)
        .Owned("channel_changes")
        .Owned("channel_owners", user: Rights.Read | Rights.Add, worker: Rights.None)
        // The database adds them by itself when a house or an owner goes.
        .Owned("channel_leftovers", user: Rights.None, worker: ReadAndChange | Rights.Remove)
        .Owned("channel_accounts", user: Rights.Read)
        .Owned("channel_requests", user: Rights.Read | Rights.Remove)
        .Owned("reviews", user: ReadAndChange, worker: NoRemoving)
        .Owned("review_mentions", worker: Rights.Read | Rights.Add | Rights.Remove)
        .Owned("message_threads", user: ReadAndChange, worker: NoRemoving)
        // Nobody is added without an invitation that they accepted, which the worker checks.
        .Owned("team_people", user: Rights.Read | Rights.Change | Rights.Remove, worker: NoRemoving)
        .Owned("house_members", worker: NoRemoving)
        .Owned("invitations", user: NoRemoving, worker: ReadAndChange | Rights.Remove)
        .Owned("invitation_houses", user: Rights.Read | Rights.Add, worker: Rights.Read)
        .Owned("house_codes", worker: Rights.None)
        // The worker removes them when their time is over.
        .Owned("code_views", user: Rights.Read, worker: ReadAndRemove)
        .Owned("cleanings", user: ReadAndChange)
        .Owned("notices", user: Rights.None)
        .Owned("cleaning_wishes", user: Rights.None, worker: ReadAndChange | Rights.Remove)
        // A remark changes only when its house gets another owner: then it is encrypted for that one.
        .Owned("task_notes", user: NoRemoving, worker: Rights.None)
        // Nobody becomes an owner, or stops being one, by a request of their own. The worker checks the invitation, or who asks.
        .Owned("co_owners", user: Rights.Read)
        .Owned("ended_owners", user: Rights.None, worker: ReadAndRemove)
        // The support's part is written by the functions below, and by nobody else.
        .Owned("support_visits", user: NoRemoving, worker: ReadAndRemove)
        .Owned("support_visit_houses", user: Rights.Read | Rights.Add, worker: Rights.None)
        .Owned("support_looks", user: Rights.Read, worker: Rights.None)
        // An owner's wish to look now moves the next reading forward, and nothing else.
        .Common("channel_progress", ReadAndChange, ReadAndChange, "requests_next_at", "requests_full_at")
        .Common("channel_budgets", Rights.None, NoRemoving)
        // Only an admin's request changes it.
        .Common("ai_choice", ReadAndChange, Rights.Read)
        .Team("house_members", $"user_id = {RowRules.Me}", ["house_id", "owner_id", "user_id", "role", "sees_contacts", "sees_codes"])
        .Team("owner_keys", $"owner_id IN (SELECT m.owner_id FROM public.house_members m WHERE m.user_id = {RowRules.Me})", ["owner_id", "mark"])
        .Team("houses", Assigned.Replace("house_id IN", "id IN", StringComparison.Ordinal),
            ["id", "owner_id", "name", "address", "postcode", "neighbourhood", "city", "country", "time_zone", "archived"])
        .Team("bookings", Coordinated, ["id", "house_id", "owner_id", "guest_name", "check_in", "check_out", "guests", "status"])
        .Team("tenancies", Coordinated, ["id", "house_id", "owner_id", "tenant_name", "starts_on", "ends_on"])
        // No column with a cost. A cleaner can only add one, to report a problem.
        .Team("maintenance_tasks", Coordinated,
            ["id", "house_id", "owner_id", "title", "category", "priority", "due_date", "status", "vendor", "completed_on", "recurrence", "notes", "created_by", "follow_up", "created_at", "updated_at"],
            add: ["id", "house_id", "owner_id", "title", "category", "priority", "due_date", "status", "vendor", "completed_on", "recurrence", "notes", "created_by", "follow_up", "created_at", "updated_at"],
            addWhen: $"{Assigned} AND created_by = {RowRules.Me} AND status = 'Planned' AND NOT follow_up",
            change: ["status", "completed_on", "follow_up", "updated_at"],
            changeWhen: $"{Coordinated} AND status = 'Done' AND follow_up")
        .Team("task_notes", Coordinated, ["id", "house_id", "owner_id", "task_id", "author_id", "text", "written_at"],
            add: ["id", "house_id", "owner_id", "task_id", "author_id", "text", "written_at"], addWhen: $"{Coordinated} AND author_id = {RowRules.Me}")
        // What they open. The code itself comes from team_code.
        .Team("house_codes", $"house_id IN (SELECT m.house_id FROM public.house_members m WHERE m.user_id = {RowRules.Me} AND m.sees_codes)", ["id", "house_id", "owner_id", "label"])
        .Team("cleanings", Assigned, ["id", "house_id", "arrives_on", "leaves_on", "next_arrival", "state", "done_at", "done_by", "updated_at"],
            change: ["state", "done_at", "done_by", "updated_at"],
            changeWhen: $"{Assigned} AND (state = 'Done' AND done_by = {RowRules.Me} OR state = 'Planned' AND done_by IS NULL)")
        .Team("notices", $"user_id = {RowRules.Me} AND {Assigned}", ["id", "house_id", "user_id", "kind", "leaves_on", "before", "created_at", "seen_at"], change: ["seen_at"])
        .Team("co_owners", $"owner_id IN (SELECT m.owner_id FROM public.house_members m WHERE m.user_id = {RowRules.Me})", ["id", "owner_id", "user_id"])
        .Team("code_views", $"user_id = {RowRules.Me}", ["id", "house_id", "user_id", "at"])
        // Everything of a person who deletes their account. Only the worker may call it.
        .Function("forget_person(text)")
        .Function("team_contact(uuid)", team: true)
        .Function("team_code(uuid)", team: true)
        // For whom a user acts. It is asked at each new connection.
        .Function("owners_of(text)", user: true)
        // Whoever manages a house gives it to owners among whom all its owners are.
        .Function("give_houses(uuid[], text)", user: true)
        // Everything the support can see: no name, contact, code, remark or text of anybody.
        .Function("support_open(bytea)", team: true)
        .Function("support_visits_open()", team: true)
        .Function("support_house(uuid, uuid)", team: true);
}
