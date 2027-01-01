// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text.Json;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>What coordinators and cleaners get of the houses of others: through the service, and from the database without it.</summary>
public sealed class TeamTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const string Period = "?from=2026-03-01&to=2026-05-01";

    private static string New(string name) => name + "-" + Guid.NewGuid().ToString("N")[..8];

    private static BookingInput Stay(DateOnly from, int nights, string guest = "Gina Guest") =>
        new(guest, from, from.AddDays(nights), 3, BookingChannel.Direct, 777m, 11m, BookingStatus.Confirmed, "Secret remark", new StayContactInput("gina@guest.test", "+447700900123"));

    private static MaintenanceInput Work(string title, decimal? cost = null, Recurrence again = Recurrence.None, MaintenanceStatus status = MaintenanceStatus.Planned) =>
        new(title, MaintenanceCategory.Repair, MaintenancePriority.Normal, new(2026, 3, 20), status, "Plumber Ltd", 555m, cost, null, again, "Behind the sink");

    private async Task<(Guid House, BookingDto Booking, MaintenanceDto Task, CodeDto Code)> HouseAsync(string owner, string name = "Sea View")
    {
        HttpClient c = api.As(owner);
        HouseDto house = await (await c.Post("/api/v1/houses", new HouseInput(name, "1 Shore Road", "N1", PropertyType.Flat, Tenure.Freehold, 2, 999_000m, null, RentalMode.ShortLet, 120m, null,
            "Private remark", City: "Athens", Currency: "EUR", TimeZone: "Europe/Athens"))).Read<HouseDto>();
        BookingDto booking = await (await c.Post($"/api/v1/houses/{house.Id}/bookings", Stay(new(2026, 3, 16), 4))).Read<BookingDto>();
        MaintenanceSaved task = await (await c.Post($"/api/v1/houses/{house.Id}/maintenance", Work("Fix the tap"))).Read<MaintenanceSaved>();
        CodeDto code = await (await c.Post($"/api/v1/codes/{house.Id}", new CodeInput("Front door", "4711#"))).Read<CodeDto>();
        return (house.Id, booking, task.Task, code);
    }

    private static async Task<JsonElement> JsonAsync(HttpClient c, string path)
    {
        using HttpResponseMessage r = await c.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
    }

    private static string Fields(JsonElement e) => string.Join(' ', e.EnumerateObject().Select(p => p.Name));

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> sent)
    {
        using HttpResponseMessage r = await sent;
        return r.StatusCode;
    }

    [Fact]
    public async Task A_cleaner_gets_the_place_and_the_dates_and_nothing_else()
    {
        string owner = New("owner"), cleaner = New("cleaner");
        (Guid house, BookingDto booking, MaintenanceDto task, CodeDto code) = await HouseAsync(owner);
        await api.HelpAsync(owner, cleaner, HouseRole.Cleaner, house);
        await api.TeamRound();
        HttpClient c = api.As(cleaner, "member");

        JsonElement place = Assert.Single((await JsonAsync(c, "/api/v1/assigned/houses")).EnumerateArray());
        Assert.Equal("id name address postcode neighbourhood city country role seesContacts seesCodes", Fields(place));
        JsonElement cleaning = Assert.Single((await JsonAsync(c, "/api/v1/assigned/cleanings" + Period)).EnumerateArray());
        Assert.Equal("id houseId arrivesOn leavesOn nextArrival state urgent late doneAt doneByYou", Fields(cleaning));
        Assert.Equal(("2026-03-16", "2026-03-20", "planned"), (cleaning.GetProperty("arrivesOn").GetString(), cleaning.GetProperty("leavesOn").GetString(), cleaning.GetProperty("state").GetString()));
        // Nobody had to look: the first cleaner sees the plan, and nothing has changed for them.
        Assert.Empty((await JsonAsync(c, "/api/v1/assigned/notices")).EnumerateArray());

        foreach (string empty in new[] { "stays" + Period, "codes" })
        {
            Assert.Empty((await JsonAsync(c, "/api/v1/assigned/" + empty)).EnumerateArray());
        }
        Assert.Equal(0, (await JsonAsync(c, "/api/v1/assigned/tasks")).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.GetAsync($"/api/v1/assigned/stays/{booking.Id}/contact")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.PostAsync($"/api/v1/assigned/codes/{code.Id}/view", null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.PostAsync($"/api/v1/assigned/tasks/{task.Id}/done", null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.GetAsync($"/api/v1/assigned/tasks/{task.Id}/notes")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.Post($"/api/v1/assigned/houses/{house}/tasks",
            new AssignedTaskInput("x", MaintenanceCategory.Other, MaintenancePriority.Low, new(2026, 4, 1), null, null))));

        // They mark it done and report a problem, which the owner sees with their name.
        string id = cleaning.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(c.Put($"/api/v1/assigned/cleanings/{id}/done", new DoneInput(true))));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(c.Post($"/api/v1/assigned/houses/{house}/problems", new ProblemInput("The lamp is broken", "In the kitchen", true))));
        HttpClient o = api.As(owner);
        CleaningDto seen = Assert.Single(await (await o.GetAsync("/api/v1/cleanings" + Period)).Read<List<CleaningDto>>());
        Assert.Equal((CleaningState.Done, cleaner), (seen.State, seen.DoneBy));
        MaintenanceDto problem = (await (await o.GetAsync($"/api/v1/houses/{house}/maintenance")).Items<MaintenanceDto>()).Single(t => t.Title == "The lamp is broken");
        Assert.Equal(("In the kitchen", MaintenancePriority.Urgent, cleaner), (problem.Notes, problem.Priority, problem.AddedBy));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(c.Put($"/api/v1/assigned/cleanings/{id}/done", new DoneInput(false))));
        Assert.Equal(CleaningState.Planned, Assert.Single(await (await o.GetAsync("/api/v1/cleanings" + Period)).Read<List<CleaningDto>>()).State);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_coordinator_gets_guests_and_tasks_but_no_money_and_the_rest_only_when_allowed(bool contacts, bool codes)
    {
        string owner = New("owner"), helper = New("coordinator");
        (Guid house, BookingDto booking, MaintenanceDto task, CodeDto code) = await HouseAsync(owner);
        await api.HelpAsync(owner, helper, HouseRole.Coordinator, house, contacts, codes);
        HttpClient c = api.As(helper, "member"), o = api.As(owner);

        JsonElement stays = await JsonAsync(c, "/api/v1/assigned/stays" + Period), tasks = await JsonAsync(c, "/api/v1/assigned/tasks");
        JsonElement stay = Assert.Single(stays.EnumerateArray()), work = Assert.Single(tasks.GetProperty("items").EnumerateArray());
        Assert.Equal("id houseId kind guest guests from to confirmed", Fields(stay));
        Assert.Equal("Gina Guest", stay.GetProperty("guest").GetString());
        Assert.Equal("id houseId title category priority dueDate status vendor completedOn recurrence notes overdue addedByYou", Fields(work));
        Assert.Equal(("Fix the tap", "Plumber Ltd"), (work.GetProperty("title").GetString(), work.GetProperty("vendor").GetString()));

        string contact = $"/api/v1/assigned/stays/{booking.Id}/contact", view = $"/api/v1/assigned/codes/{code.Id}/view";
        if (contacts)
        {
            Assert.Equal(new AssignedContactDto("+447700900123", "gina@guest.test"), await (await c.GetAsync(contact)).Read<AssignedContactDto>());
        }
        else
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.GetAsync(contact)));
        }
        if (codes)
        {
            Assert.Equal("Front door", Assert.Single(await (await c.GetAsync("/api/v1/assigned/codes")).Read<List<AssignedCodeDto>>()).Label);
            Assert.Equal("4711#", (await (await c.PostAsync(view, null)).Read<CodeTextDto>()).Code);
        }
        else
        {
            Assert.Empty(await (await c.GetAsync("/api/v1/assigned/codes")).Read<List<AssignedCodeDto>>());
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.PostAsync(view, null)));
        }
        CodeViewDto[] views = [.. await (await o.GetAsync("/api/v1/team/code-views")).Items<CodeViewDto>()];
        Assert.Equal(codes ? [(helper, "Front door")] : [], views.Select(v => (v.Person, v.Code)));

        // Each writes, and the other reads it.
        string notes = $"/api/v1/assigned/tasks/{task.Id}/notes", own = $"/api/v1/houses/{house}/maintenance/{task.Id}/notes";
        await (await c.Post(notes, new TaskNoteInput("The plumber comes on Friday"))).Read<AssignedNoteDto>();
        await (await o.Post(own, new TaskNoteInput("Good"))).Read<TaskNoteDto>();
        Assert.Equal([(NoteAuthor.You, "The plumber comes on Friday"), (NoteAuthor.Owner, "Good")], (await (await c.GetAsync(notes)).Read<List<AssignedNoteDto>>()).Select(n => (n.Author, n.Text)));
        Assert.Equal([(helper, false), (null, true)], (await (await o.GetAsync(own)).Read<List<TaskNoteDto>>()).Select(n => (n.Author, n.Yours)));
        AssignedTaskDto added = await (await c.Post($"/api/v1/assigned/houses/{house}/tasks",
            new AssignedTaskInput("Cut the hedge", MaintenanceCategory.Garden, MaintenancePriority.Low, new(2026, 4, 1), "Gardener", "Not the roses"))).Read<AssignedTaskDto>();
        Assert.True(added.AddedByYou);
        MaintenanceDto mine = (await (await o.GetAsync($"/api/v1/houses/{house}/maintenance")).Items<MaintenanceDto>()).Single(t => t.Id == added.Id);
        Assert.Equal(("Cut the hedge", "Gardener", "Not the roses", helper), (mine.Title, mine.Vendor, mine.Notes, mine.AddedBy));
    }

    [Fact]
    public async Task A_task_that_a_coordinator_finishes_brings_the_expense_and_the_next_one_once()
    {
        string owner = New("owner"), helper = New("coordinator");
        (Guid house, _, _, _) = await HouseAsync(owner);
        HttpClient o = api.As(owner), c = api.As(helper, "member");
        MaintenanceDto task = (await (await o.Post($"/api/v1/houses/{house}/maintenance", Work("Boiler", 80m, Recurrence.Yearly))).Read<MaintenanceSaved>()).Task;
        await api.HelpAsync(owner, helper, HouseRole.Coordinator, house);

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(c.PostAsync($"/api/v1/assigned/tasks/{task.Id}/done", null)));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(c.PostAsync($"/api/v1/assigned/tasks/{task.Id}/done", null)));
        async Task CheckAsync()
        {
            List<MaintenanceDto> all = [.. (await (await o.GetAsync($"/api/v1/houses/{house}/maintenance")).Items<MaintenanceDto>()).Where(t => t.Title == "Boiler")];
            Assert.Equal([(MaintenanceStatus.Planned, new DateOnly(2027, 3, 20)), (MaintenanceStatus.Done, new DateOnly(2026, 3, 20))], all.Select(t => (t.Status, t.DueDate)));
            Assert.Equal(80m, Assert.Single(await (await o.GetAsync($"/api/v1/houses/{house}/ledger")).Items<LedgerDto>()).Amount);
        }
        // The owner saves it before the worker came by.
        await (await o.Put($"/api/v1/houses/{house}/maintenance/{task.Id}", Work("Boiler", 80m, Recurrence.Yearly, MaintenanceStatus.Done))).Read<MaintenanceSaved>();
        await CheckAsync();
        await api.TeamRound();
        await CheckAsync();
        await (await o.Put($"/api/v1/houses/{house}/maintenance/{task.Id}", Work("Boiler", 80m, Recurrence.Yearly, MaintenanceStatus.Done))).Read<MaintenanceSaved>();
        await CheckAsync();

        // And the other way round.
        MaintenanceDto chimney = (await (await o.Post($"/api/v1/houses/{house}/maintenance", Work("Chimney", 30m, Recurrence.Monthly))).Read<MaintenanceSaved>()).Task;
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(c.PostAsync($"/api/v1/assigned/tasks/{chimney.Id}/done", null)));
        await api.TeamRound();
        await api.TeamRound();
        Assert.Equal(2, (await (await o.GetAsync($"/api/v1/houses/{house}/maintenance")).Items<MaintenanceDto>()).Count(t => t.Title == "Chimney"));
        Assert.Contains(await (await o.GetAsync($"/api/v1/houses/{house}/ledger")).Items<LedgerDto>(), e => e.Amount == 30m && e.Description == "Chimney");
    }

    [Fact]
    public async Task One_account_owns_one_house_coordinates_another_and_cleans_a_third()
    {
        string dana = New("dana"), ann = New("ann"), ben = New("ben");
        (Guid a, _, _, _) = await HouseAsync(dana, "A");
        (Guid b, _, MaintenanceDto taskB, _) = await HouseAsync(ann, "B");
        (Guid c, BookingDto bookingC, MaintenanceDto taskC, CodeDto codeC) = await HouseAsync(ben, "C");
        await HouseAsync(ben, "Not hers");
        await api.HelpAsync(ann, dana, HouseRole.Coordinator, b);
        await api.HelpAsync(ben, dana, HouseRole.Cleaner, c, codes: true);
        HttpClient d = api.As(dana);

        Assert.Equal([a], (await (await d.GetAsync("/api/v1/houses")).Read<List<HouseDto>>()).Select(h => h.Id));
        Assert.Equal([(b, HouseRole.Coordinator), (c, HouseRole.Cleaner)], (await (await d.GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>()).Select(h => (h.Id, h.Role)));
        Assert.Equal([b], (await (await d.GetAsync("/api/v1/assigned/stays" + Period)).Read<List<AssignedStayDto>>()).Select(s => s.HouseId));
        Assert.Equal([taskB.Id], (await (await d.GetAsync("/api/v1/assigned/tasks")).Items<AssignedTaskDto>()).Select(t => t.Id));
        Assert.Equal([c], (await (await d.GetAsync("/api/v1/assigned/codes")).Read<List<AssignedCodeDto>>()).Select(x => x.HouseId));
        Assert.Equal("4711#", (await (await d.PostAsync($"/api/v1/assigned/codes/{codeC.Id}/view", null)).Read<CodeTextDto>()).Code);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(d.GetAsync($"/api/v1/assigned/stays/{bookingC.Id}/contact")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(d.PostAsync($"/api/v1/assigned/tasks/{taskC.Id}/done", null)));
        // What an owner calls is for the own house alone.
        foreach (Guid other in new[] { b, c })
        {
            foreach (string path in new[] { "", "/summary", "/bookings", "/maintenance", "/ledger", "/facts", "/channel", "/tenancies" })
            {
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(d.GetAsync($"/api/v1/houses/{other}{path}")));
            }
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(d.GetAsync($"/api/v1/codes/{other}")));
        }
    }

    [Fact]
    public async Task Whoever_is_removed_or_gets_less_has_less_at_the_next_request()
    {
        string owner = New("owner"), helper = New("helper");
        (Guid house, BookingDto booking, _, CodeDto code) = await HouseAsync(owner);
        await api.HelpAsync(owner, helper, HouseRole.Coordinator, house, contacts: true, codes: true);
        HttpClient o = api.As(owner), c = api.As(helper, "member");
        string view = $"/api/v1/assigned/codes/{code.Id}/view", contact = $"/api/v1/assigned/stays/{booking.Id}/contact";
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(c.PostAsync(view, null)));
        TeamPersonDto person = Assert.Single((await (await o.GetAsync("/api/v1/team")).Read<TeamDto>()).People);

        await (await o.Put($"/api/v1/team/people/{person.Id}", new TeamPersonInput("Helen", [new(house, HouseRole.Cleaner, false, false)]))).Read<TeamPersonDto>();
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.PostAsync(view, null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.GetAsync(contact)));
        Assert.Empty(await (await c.GetAsync("/api/v1/assigned/stays" + Period)).Read<List<AssignedStayDto>>());
        Assert.Equal("Helen", Assert.Single(await (await o.GetAsync("/api/v1/team/code-views")).Items<CodeViewDto>()).Person);

        await (await o.Post("/api/v1/team/invitations", new InvitationInput("another@mail.test", null, HouseRole.Cleaner, [house], false, false))).Read<InvitationDto>();
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(o.DeleteAsync($"/api/v1/team/people/{person.Id}")));
        Assert.Empty(await (await c.GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.Post($"/api/v1/assigned/houses/{house}/problems", new ProblemInput("x", null, false))));
        TeamDto left = await (await o.GetAsync("/api/v1/team")).Read<TeamDto>();
        Assert.Empty(left.People);
        Assert.Single(left.Invitations);
        // The note of who saw the code stays.
        Assert.Null(Assert.Single(await (await o.GetAsync("/api/v1/team/code-views")).Items<CodeViewDto>()).Person);
    }

    [Fact]
    public async Task An_archived_house_is_closed_to_helpers()
    {
        string owner = New("owner"), helper = New("helper");
        (Guid house, BookingDto booking, _, CodeDto code) = await HouseAsync(owner);
        await api.HelpAsync(owner, helper, HouseRole.Coordinator, house, contacts: true, codes: true);
        HttpClient c = api.As(helper, "member");
        await api.Db(db => db.Houses.Where(h => h.Id == house).ExecuteUpdateAsync(u => u.SetProperty(h => h.Archived, true)));
        Assert.Empty(await (await c.GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.PostAsync($"/api/v1/assigned/codes/{code.Id}/view", null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.GetAsync($"/api/v1/assigned/stays/{booking.Id}/contact")));
    }

    [Fact]
    public async Task An_invitation_works_once_for_its_address_and_for_seven_days()
    {
        string owner = New("owner"), helper = New("helper");
        (Guid house, _, _, _) = await HouseAsync(owner);
        HttpClient o = api.As(owner);
        async Task<string> InviteAsync()
        {
            await (await o.Post("/api/v1/team/invitations", new InvitationInput($" {helper.ToUpperInvariant()}@mail.test ", "Hal", HouseRole.Cleaner, [house], false, true))).Read<InvitationDto>();
            return api.Mail.Invited[^1].Token;
        }
        Task<HttpStatusCode> AcceptAsync(string who, string token) => StatusAsync(api.As(who, "member").Post("/api/v1/team/invitations/accept", new AcceptInput(token)));

        string first = await InviteAsync(), second = await InviteAsync();
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(helper, first));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(New("thief"), second));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(New("unconfirmed"), second));
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(helper, new string('A', 43)));
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(helper, "x"));
        InvitationDto open = Assert.Single((await (await o.GetAsync("/api/v1/team")).Read<TeamDto>()).Invitations);
        Assert.Equal((helper + "@mail.test", "Hal", true), (open.Email, open.Name, open.SeesCodes));

        // Of two clicks at the same moment one counts.
        HttpStatusCode[] both = await Task.WhenAll(AcceptAsync(helper, second), AcceptAsync(helper, second));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotFound], both.Order());
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(helper, second));
        TeamDto team = await (await o.GetAsync("/api/v1/team")).Read<TeamDto>();
        Assert.Empty(team.Invitations);
        Assert.Equal(new MemberHouse(house, HouseRole.Cleaner, false, true), Assert.Single(Assert.Single(team.People).Houses));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(o.Post("/api/v1/team/invitations", new InvitationInput(helper + "@mail.test", null, HouseRole.Cleaner, [house], false, false))));

        helper = New("late");
        string late = await InviteAsync();
        await api.Db(db => db.Invitations.ExecuteUpdateAsync(u => u.SetProperty(i => i.ExpiresAt, api.Time.Now)));
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(helper, late));
        helper = New("unwanted");
        string taken = await InviteAsync();
        InvitationDto unwanted = Assert.Single((await (await o.GetAsync("/api/v1/team")).Read<TeamDto>()).Invitations);
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(o.DeleteAsync($"/api/v1/team/invitations/{unwanted.Id}")));
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(helper, taken));
    }

    [Fact]
    public async Task Nobody_invites_to_a_house_of_someone_else_or_themself_or_without_end()
    {
        string owner = New("owner"), other = New("other");
        (Guid house, _, _, _) = await HouseAsync(owner);
        (Guid foreign, _, _, _) = await HouseAsync(other);
        HttpClient o = api.As(owner);
        Task<HttpStatusCode> InviteAsync(string email, HouseRole role = HouseRole.Cleaner, bool contacts = false, params Guid[] houses) =>
            StatusAsync(o.Post("/api/v1/team/invitations", new InvitationInput(email, null, role, houses, contacts, false)));
        Assert.Equal(HttpStatusCode.NotFound, await InviteAsync("a@mail.test", houses: [house, foreign]));
        Assert.Equal(HttpStatusCode.BadRequest, await InviteAsync("a@mail.test", houses: []));
        Assert.Equal(HttpStatusCode.BadRequest, await InviteAsync("not an address", houses: [house]));
        Assert.Equal(HttpStatusCode.BadRequest, await InviteAsync("a@mail.test", HouseRole.Cleaner, contacts: true, house));

        Assert.Equal(HttpStatusCode.OK, await InviteAsync(owner + "@mail.test", houses: [house]));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(o.Post("/api/v1/team/invitations/accept", new AcceptInput(api.Mail.Invited[^1].Token))));

        api.Mail.Answer = MailAnswer.Unavailable;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await InviteAsync("a@mail.test", houses: [house]));
        api.Mail.Answer = MailAnswer.TooMany;
        Assert.Equal(HttpStatusCode.Conflict, await InviteAsync("a@mail.test", houses: [house]));
        api.Mail.Answer = MailAnswer.Taken;
        Assert.Single((await (await o.GetAsync("/api/v1/team")).Read<TeamDto>()).Invitations);
        // Those that could not be sent count too.
        for (int i = 3; i < InvitationService.MaxPerDay; i++)
        {
            Assert.Equal(HttpStatusCode.OK, await InviteAsync($"p{i}@mail.test", houses: [house]));
        }
        Assert.Equal(HttpStatusCode.Conflict, await InviteAsync("last@mail.test", houses: [house]));
    }

    [Fact]
    public async Task Neither_the_assistant_nor_someone_invited_lets_people_in_or_reads_codes()
    {
        string owner = New("owner");
        (Guid house, _, _, _) = await HouseAsync(owner);
        using HttpClient assistant = api.As(owner);
        assistant.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.HousesMcp);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(assistant.GetAsync("/api/v1/houses")));
        foreach (string path in new[] { "team", "team/code-views", "codes/" + house, "assigned/houses", "assigned/codes" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(assistant.GetAsync("/api/v1/" + path)));
        }
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(api.As(owner, "member").Post("/api/v1/team/invitations", new InvitationInput("a@mail.test", null, HouseRole.Cleaner, [house], false, false))));
    }

    [Fact]
    public async Task Someone_invited_gets_the_rights_of_an_owner_with_their_first_house()
    {
        var auth = (TestAuthApiClient)api.Services.GetRequiredService<Fbmcp.Auth.AuthApiClient>();
        string helper = New("helper"), owner = New("owner");
        var house = new HouseInput("Mine", "", null, PropertyType.Flat, Tenure.Freehold, 1, null, null, RentalMode.ShortLet, null, null, null, Currency: "EUR");
        await (await api.As(helper, "member").Post("/api/v1/houses", house)).Read<HouseDto>();
        await (await api.As(owner).Post("/api/v1/houses", house)).Read<HouseDto>();
        Assert.Contains(helper, auth.Owners);
        Assert.DoesNotContain(owner, auth.Owners);
    }

    [Fact]
    public async Task The_cleaner_hears_of_every_change_and_of_the_next_day_in_one_email_each()
    {
        string owner = New("owner"), cleaner = New("cleaner"), second = New("second");
        (Guid house, BookingDto first, _, _) = await HouseAsync(owner);
        await api.HelpAsync(owner, cleaner, HouseRole.Cleaner, house);
        await api.TeamRound();
        HttpClient o = api.As(owner), c = api.As(cleaner, "member");
        string bookings = $"/api/v1/houses/{house}/bookings";
        async Task<List<(NoticeKind, DateOnly)>> NoticesAsync() => [.. (await (await c.GetAsync("/api/v1/assigned/notices")).Read<List<NoticeDto>>()).Where(n => !n.Seen).Select(n => (n.Kind, n.LeavesOn)).Order()];
        List<CleaningNews> Mails(string who) => [.. api.Mail.Told.Where(t => t.User == "user-" + who).Select(t => t.News)];
        DateTimeOffset start = api.Time.Now;
        try
        {
            // A new guest on the day the first one leaves.
            BookingDto next = await (await o.Post(bookings, Stay(new(2026, 3, 20), 2))).Read<BookingDto>();
            await api.TeamRound();
            Assert.Equal([(NoticeKind.New, new(2026, 3, 22)), (NoticeKind.Urgent, new(2026, 3, 20))], await NoticesAsync());
            await (await o.Put($"{bookings}/{next.Id}", Stay(new(2026, 3, 20), 3))).Read<BookingDto>();
            await api.TeamRound();
            Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(o.DeleteAsync($"{bookings}/{next.Id}")));
            await api.TeamRound();
            Assert.Equal([(NoticeKind.New, new(2026, 3, 22)), (NoticeKind.Moved, new(2026, 3, 23)), (NoticeKind.Cancelled, new(2026, 3, 23)), (NoticeKind.Urgent, new(2026, 3, 20))], await NoticesAsync());
            Assert.Empty(Mails(cleaner));
            api.Time.Now += TeamWork.Gather;
            api.Mail.Answer = MailAnswer.Unavailable;
            await api.TeamRound();
            api.Mail.Answer = MailAnswer.Taken;
            await api.TeamRound();
            Assert.Empty(Mails(cleaner));
            api.Time.Now += TimeSpan.FromMinutes(5);
            await api.TeamRound();
            await api.TeamRound();
            Assert.Equal([new CleaningNews(1, 1, 1, 1, 0, 0)], Mails(cleaner));

            // A second cleaner hears from now on. What was seen in the portal needs no email.
            await api.HelpAsync(owner, second, HouseRole.Cleaner, house);
            await (await o.Put($"{bookings}/{first.Id}", Stay(new(2026, 3, 16), 5))).Read<BookingDto>();
            await api.TeamRound();
            Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(c.Post("/api/v1/assigned/notices/seen", new SeenInput(api.Time.Now))));
            Assert.Empty(await NoticesAsync());
            api.Time.Now += TeamWork.Gather;
            await api.TeamRound();
            Assert.Single(Mails(cleaner));
            Assert.Equal([new CleaningNews(0, 1, 0, 0, 0, 0)], Mails(second));

            // In Athens it is 18:00 when it is 16:00 in London.
            api.Time.Now = new(2026, 3, 20, 15, 59, 0, TimeSpan.Zero);
            await api.TeamRound();
            Assert.Single(Mails(second));
            api.Time.Now = api.Time.Now.AddMinutes(1);
            await api.TeamRound();
            await api.TeamRound();
            Assert.Equal(new CleaningNews(0, 0, 0, 0, 1, 0), Mails(second)[^1]);
            Assert.Equal((2, 2), (Mails(second).Count, Mails(cleaner).Count));

            // Without a cleaner there is nothing to plan.
            foreach (TeamPersonDto p in (await (await o.GetAsync("/api/v1/team")).Read<TeamDto>()).People)
            {
                await StatusAsync(o.DeleteAsync($"/api/v1/team/people/{p.Id}"));
            }
            await api.TeamRound();
            Assert.DoesNotContain(await (await o.GetAsync("/api/v1/cleanings" + Period)).Read<List<CleaningDto>>(), x => x.State == CleaningState.Planned);
        }
        finally
        {
            api.Time.Now = start;
        }
    }

    /// <summary>The same without this service's code: whatever a forgotten filter asks for, the database gives no more.</summary>
    [Fact]
    public async Task The_database_itself_keeps_to_the_roles()
    {
        string owner = New("owner"), coordinator = New("coordinator"), cleaner = New("cleaner");
        (Guid house, BookingDto booking, MaintenanceDto task, CodeDto code) = await HouseAsync(owner);
        await HouseAsync(New("other"));
        await (await api.As(owner).Post($"/api/v1/houses/{house}/tenancies", new TenancyInput("Tina Tenant", new(2026, 6, 1), new(2026, 9, 1), 900m, null, 1, null))).Read<TenancyDto>();
        await api.HelpAsync(owner, coordinator, HouseRole.Coordinator, house);
        await api.HelpAsync(owner, cleaner, HouseRole.Cleaner, house);
        await api.TeamRound();
        await using var db = new NpgsqlConnection(api.Database.As(TestDatabase.Team));
        await db.OpenAsync();
#pragma warning disable CA2100 // Written here.
        async Task<object?> AskAsync(string sql)
        {
            await using NpgsqlTransaction tx = await db.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(sql, db);
            object? value = sql.StartsWith("SELECT", StringComparison.Ordinal) ? await command.ExecuteScalarAsync() : await command.ExecuteNonQueryAsync();
            await tx.RollbackAsync();
            return value;
        }
#pragma warning restore CA2100
        Task BecomeAsync(string user) => new NpgsqlCommand($"SELECT set_config('{RowRules.UserSetting}', '{user}', false)", db).ExecuteNonQueryAsync();
        async Task DeniedAsync(string sql)
        {
            PostgresException e = await Assert.ThrowsAsync<PostgresException>(() => AskAsync(sql));
            Assert.True(e.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{sql}: {e.SqlState} {e.MessageText}");
        }
        string[] tables = ["houses", "house_members", "bookings", "tenancies", "maintenance_tasks", "house_codes", "cleanings", "owner_keys"];
        async Task<long[]> CountAsync()
        {
            var all = new List<long>();
            foreach (string t in tables)
            {
                all.Add((long)(await AskAsync($"SELECT count(*) FROM {t}"))!);
            }
            return [.. all];
        }

        Assert.All(await CountAsync(), n => Assert.Equal(0, n));
        await BecomeAsync("user-" + owner);
        Assert.All(await CountAsync(), n => Assert.Equal(0, n));
        await BecomeAsync("user-" + coordinator);
        Assert.Equal<long[]>([1, 1, 1, 1, 1, 0, 2, 1], await CountAsync());
        await BecomeAsync("user-" + cleaner);
        Assert.Equal<long[]>([1, 1, 0, 0, 0, 0, 2, 1], await CountAsync());
        Assert.Equal(0L, await AskAsync($"SELECT count(*) FROM team_contact('{booking.Id}')"));
        Assert.Equal(0L, await AskAsync($"SELECT count(*) FROM team_code('{code.Id}')"));

        foreach (string who in new[] { coordinator, cleaner })
        {
            await BecomeAsync("user-" + who);
            foreach (string closed in new[]
                     {
                         "SELECT notes FROM houses", "SELECT purchase_price FROM houses", "SELECT guest_phone FROM bookings", "SELECT guest_email FROM bookings", "SELECT notes FROM bookings",
                         "SELECT gross_amount FROM bookings", "SELECT monthly_rent FROM tenancies", "SELECT tenant_phone FROM tenancies", "SELECT estimated_cost FROM maintenance_tasks",
                         "SELECT actual_cost FROM maintenance_tasks", "SELECT code FROM house_codes", "SELECT * FROM ledger_entries", "INSERT INTO ledger_entries DEFAULT VALUES", "INSERT INTO bookings DEFAULT VALUES", "INSERT INTO night_prices DEFAULT VALUES", "SELECT * FROM night_prices", "SELECT * FROM reviews",
                         "SELECT * FROM message_threads", "SELECT * FROM house_facts", "SELECT * FROM channel_links", "SELECT * FROM people", "SELECT * FROM team_people", "SELECT * FROM invitations",
                         "SELECT * FROM code_views", "SELECT stay_id FROM cleanings", "SELECT cleaning_id FROM notices",
                         $"UPDATE house_members SET role = 'Coordinator' WHERE house_id = '{house}'", "UPDATE house_members SET sees_codes = true",
                         "UPDATE maintenance_tasks SET title = 'x'", "UPDATE maintenance_tasks SET actual_cost = 1", "DELETE FROM maintenance_tasks", "DELETE FROM cleanings", "DELETE FROM notices",
                         "UPDATE cleanings SET leaves_on = '2030-01-01'", "UPDATE bookings SET status = 'Cancelled'", "UPDATE houses SET archived = true", "DELETE FROM bookings",
                         $"INSERT INTO house_members (house_id, owner_id, user_id, role, sees_contacts, sees_codes, added_at) VALUES ('{house}', 'x', 'user-{who}', 'Coordinator', true, true, now())",
                         $"INSERT INTO code_views (id, house_id, user_id, at) VALUES (gen_random_uuid(), '{house}', 'x', now())",
                         $"UPDATE cleanings SET state = 'Done', done_at = now(), done_by = 'user-{owner}'", "UPDATE cleanings SET state = 'Cancelled'",
                         $"SET ROLE {TestDatabase.Worker}", $"SET ROLE {TestDatabase.User}", $"SET ROLE {TestDatabase.Owner}", "CREATE TABLE another (id int)",
                     })
            {
                await DeniedAsync(closed);
            }
        }
        // Done by themself is what they may write, and a task of their own, with no cost.
        Assert.Equal(2, await AskAsync($"UPDATE cleanings SET state = 'Done', done_at = now(), done_by = 'user-{cleaner}'"));
        string Add(string by, string more = "", string value = "") =>
            $"INSERT INTO maintenance_tasks (id, house_id, owner_id, title, category, priority, due_date, status, recurrence, created_by, follow_up, created_at, updated_at{more}) VALUES (gen_random_uuid(), '{house}', 'x', 'e1:x', 'Repair', 'Normal', '2026-04-01', 'Planned', 'None', '{by}', false, now(), now(){value})";
        Assert.Equal(1, await AskAsync(Add("user-" + cleaner)));
        await DeniedAsync(Add("user-" + owner));
        await DeniedAsync(Add("user-" + cleaner, ", actual_cost", ", 5"));
        Assert.Equal(0, await AskAsync($"UPDATE maintenance_tasks SET status = 'Done', follow_up = true WHERE id = '{task.Id}'"));
        await BecomeAsync("user-" + coordinator);
        Assert.Equal(1, await AskAsync($"UPDATE maintenance_tasks SET status = 'Done', follow_up = true WHERE id = '{task.Id}'"));
        // Without the mark the owner's ledger would miss it.
        await DeniedAsync($"UPDATE maintenance_tasks SET status = 'Done' WHERE id = '{task.Id}'");
        await DeniedAsync($"UPDATE maintenance_tasks SET status = 'Cancelled', follow_up = true WHERE id = '{task.Id}'");
    }
}
