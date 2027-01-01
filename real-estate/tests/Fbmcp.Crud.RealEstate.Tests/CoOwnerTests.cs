// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using Fbmcp.Auth.Database;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>People who own a house together: they have the same rights, and nobody loses or sees anything else through it.</summary>
#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
public sealed class CoOwnerTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private readonly ChannelApi _api = new(false, ("Messages", "true"), ("Reviews", "true"));

    public Task InitializeAsync() => _api.InitializeAsync();

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    private const string Period = "?from=2026-01-01&to=2026-04-01";

    private static string New(string name) => name + "-" + Guid.NewGuid().ToString("N")[..8];

    private static BookingInput Stay(DateOnly from, string guest, string email) =>
        new(guest, from, from.AddDays(3), 2, BookingChannel.Direct, 300m, 0m, BookingStatus.Confirmed, guest + " remark", new StayContactInput(email, "+447700900123"));

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> sent)
    {
        using HttpResponseMessage r = await sent;
        return r.StatusCode;
    }

    private async Task<Guid> HouseAsync(string owner, string name) =>
        (await (await _api.As(owner).Post("/api/v1/houses", new HouseInput(name, "1 Shore Road", "N1", PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null,
            "House remark of " + owner, City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens", ContactEmail: "host@mail.test", ContactPhone: "+30 210 0000000"))).Read<HouseDto>()).Id;

    private async Task<string> InviteAsync(string owner, string other, params Guid[] houses)
    {
        await (await _api.As(owner).Post("/api/v1/team/invitations", new InvitationInput(other + "@mail.test", null, HouseRole.CoOwner, houses, false, false))).Read<InvitationDto>();
        return _api.Mail.Invited[^1].Token;
    }

    private Task<HttpStatusCode> AcceptAsync(string user, string token) => StatusAsync(_api.As(user, "member").Post("/api/v1/team/invitations/accept", new AcceptInput(token)));

    private async Task ShareAsync(string owner, string other, params Guid[] houses) => Assert.Equal(HttpStatusCode.OK, await AcceptAsync(other, await InviteAsync(owner, other, houses)));

    private async Task<TeamDto> TeamAsync(string user) => await (await _api.As(user).GetAsync("/api/v1/team")).Read<TeamDto>();

    private async Task<HouseDto> ReadAsync(string user, Guid house) => await (await _api.As(user).GetAsync($"/api/v1/houses/{house}")).Read<HouseDto>();

    private async Task<IReadOnlyList<BookingDto>> StaysAsync(string user, Guid house) => await (await _api.As(user).GetAsync($"/api/v1/houses/{house}/bookings")).Items<BookingDto>();

    private async Task<BookingDto> BookAsync(string user, Guid house, DateOnly from, string guest, string email = "guest@mail.test") =>
        await (await _api.As(user).Post($"/api/v1/houses/{house}/bookings", Stay(from, guest, email))).Read<BookingDto>();

    /// <summary>Everything of a house that is encrypted, as this user reads it.</summary>
    private async Task<string[]> TextsAsync(string user, Guid house)
    {
        HttpClient c = _api.As(user);
        string at = "/api/v1/houses/" + house;
        HouseDto h = await ReadAsync(user, house);
        var texts = new List<string?> { h.Notes };
        foreach (BookingDto b in await StaysAsync(user, house))
        {
            texts.AddRange([b.GuestName, b.Notes, (await (await c.GetAsync($"{at}/bookings/{b.Id}/contact")).Read<StayContactDto>()).Email]);
        }
        foreach (TenancyDto t in await (await c.GetAsync(at + "/tenancies")).Read<List<TenancyDto>>())
        {
            texts.Add(t.TenantName);
        }
        foreach (MaintenanceDto t in await (await c.GetAsync(at + "/maintenance")).Items<MaintenanceDto>())
        {
            texts.AddRange([t.Title, t.Notes]);
            texts.AddRange((await (await c.GetAsync($"{at}/maintenance/{t.Id}/notes")).Read<List<TaskNoteDto>>()).Select(n => n.Text));
        }
        texts.AddRange((await (await c.GetAsync(at + "/ledger")).Items<LedgerDto>()).Select(e => e.Description));
        texts.AddRange((await (await c.GetAsync(at + "/facts")).Items<FactDto>()).Select(f => f.Text));
        texts.AddRange((await (await c.GetAsync("/api/v1/codes/" + house)).Read<List<CodeDto>>()).SelectMany(k => new[] { k.Label, k.Code }));
        texts.AddRange((await (await c.GetAsync("/api/v1/reviews?houseId=" + house)).Items<ReviewDto>()).Select(r => r.Text));
        Assert.DoesNotContain(null, texts);
        return [.. texts.Select(t => t!)];
    }

    /// <summary>One of each thing that is encrypted, written by this user.</summary>
    private async Task FillAsync(string user, Guid house, DateOnly from)
    {
        HttpClient c = _api.As(user);
        string at = "/api/v1/houses/" + house;
        await BookAsync(user, house, from, "Guest by " + user);
        await (await c.Post(at + "/tenancies", new TenancyInput("Tenant by " + user, from.AddYears(2), from.AddYears(2).AddMonths(1), 900m, null, 1, null))).Read<TenancyDto>();
        MaintenanceSaved task = await (await c.Post(at + "/maintenance", new MaintenanceInput(
            "Task by " + user, MaintenanceCategory.Repair, MaintenancePriority.Normal, from, MaintenanceStatus.Planned, null, null, null, null, Recurrence.None, "Notes by " + user))).Read<MaintenanceSaved>();
        await (await c.Post($"{at}/maintenance/{task.Task.Id}/notes", new TaskNoteInput("Word by " + user))).Read<TaskNoteDto>();
        await (await c.Post(at + "/ledger", new LedgerInput(from, LedgerKind.Expense, LedgerCategory.Utilities, 50m, "Bill by " + user))).Read<LedgerDto>();
        await (await c.Post(at + "/facts", new FactInput("Fact by " + user, null, null, null, FactAudience.Anyone))).Read<FactDto>();
        await (await c.Post("/api/v1/codes/" + house, new CodeInput("Door by " + user, "4711"))).Read<CodeDto>();
    }

    /// <summary>Does something as the database account of signed-in users, with no service in between.</summary>
    private async Task<T> AsUserAsync<T>(string user, Func<RealEstateDbContext, Task<T>> what)
    {
        await using AsyncServiceScope scope = _api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<DatabaseSession>().ActAs("user-" + user);
        return await what(scope.ServiceProvider.GetRequiredService<RealEstateDbContext>());
    }

    [Fact]
    public async Task Both_read_and_change_everything_that_either_wrote()
    {
        string anna = New("anna"), ben = New("ben");
        Guid house = await HouseAsync(anna, "Sea View");
        await FillAsync(anna, house, new(2026, 4, 1));
        string review = "review-" + house;
        await _api.Db(async db =>
        {
            var r = new Review { Id = review, HouseId = house, Platform = "Airbnb", Text = "Lovely", WrittenAt = _api.Time.Now, SortedAt = _api.Time.Now };
            r.Mentions.Add(new ReviewMention { Topic = "location", Good = true, Quote = "near the sea" });
            db.Reviews.Add(r);
            await db.SaveChangesAsync();
        });
        string[] before = await TextsAsync(anna, house);

        await ShareAsync(anna, ben, house);

        Assert.Equal(before, await TextsAsync(anna, house));
        Assert.Equal(before, await TextsAsync(ben, house));
        await FillAsync(ben, house, new(2026, 5, 1));
        string[] after = await TextsAsync(ben, house);
        Assert.Contains("Bill by " + ben, after);
        Assert.Equal(before.Length + 11, after.Length);
        Assert.Equal(after, await TextsAsync(anna, house));
        await _api.Db(async db =>
        {
            Assert.Equal("near the sea", (await db.Reviews.AsNoTracking().Include(r => r.Mentions).SingleAsync(r => r.Id == review)).Mentions.Single().Quote!.Text);
            // Everything belongs to both, under an id of its own, and nothing of the house to one of them.
            string owner = (await db.Houses.SingleAsync(h => h.Id == house)).OwnerId;
            Assert.True(Guid.TryParse(owner, out _));
            foreach (string table in new[] { "bookings", "tenancies", "people", "person_marks", "maintenance_tasks", "task_notes", "ledger_entries", "house_facts", "house_codes", "reviews", "review_mentions" })
            {
#pragma warning disable EF1002 // The names are above.
                Assert.Equal(0, await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table} WHERE owner_id IN ({{0}}, {{1}})", "user-" + anna, "user-" + ben).SingleAsync());
                Assert.NotEqual(0, await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table} WHERE owner_id = {{0}}", owner).SingleAsync());
#pragma warning restore EF1002
            }
        });

        // Anna manages it, and Ben does not.
        (HouseDto hers, HouseDto his) = (await ReadAsync(anna, house), await ReadAsync(ben, house));
        Assert.Equal((true, false), (hers.Manages, his.Manages));
        Assert.NotNull(hers.Ownership);
        Assert.Equal(hers.Ownership, his.Ownership);
        OwnershipDto seen = Assert.Single((await TeamAsync(ben)).Ownerships);
        Assert.Equal([house], seen.HouseIds);
        Assert.Equal([(anna + "@mail.test", false, true), (ben + "@mail.test", true, false)], seen.Owners.Select(o => (o.Email, o.You, o.Manages)));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(_api.As(ben).DeleteAsync($"/api/v1/houses/{house}")));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(_api.As(ben).Post("/api/v1/team/invitations", new InvitationInput("third@mail.test", null, HouseRole.CoOwner, [house], false, false))));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(_api.As(anna).DeleteAsync($"/api/v1/houses/{house}")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(ben).GetAsync($"/api/v1/houses/{house}")));
    }

    /// <summary>Whoever adds an encrypted text has to decide what becomes of it. Forgotten, the new owners could not read it.</summary>
    [Fact]
    public async Task Every_encrypted_text_goes_with_its_house_or_says_that_it_does_not() => await _api.Db(db =>
    {
        IEnumerable<string> encrypted = db.Model.GetEntityTypes().Where(t => t.GetProperties().Any(p => p.ClrType == typeof(Sealed))).Select(t => t.ClrType.Name);
        Assert.Equal(encrypted.Order(StringComparer.Ordinal), HouseSharing.Moved.Concat(HouseSharing.NotMoved).Select(t => t.Name).Order(StringComparer.Ordinal));
        return Task.CompletedTask;
    });

    [Fact]
    public async Task A_guest_of_two_houses_shows_nothing_of_the_one_that_is_not_shared()
    {
        string anna = New("anna"), ben = New("ben");
        Guid shared = await HouseAsync(anna, "Shared"), secret = await HouseAsync(anna, "Secret");
        BookingDto here = await BookAsync(anna, shared, new(2026, 2, 1), "Gina Guest", "gina@mail.test");
        BookingDto there = await BookAsync(anna, secret, new(2026, 2, 10), "Gina Guest", "gina@mail.test");
        await ShareAsync(anna, ben, shared);

        HttpClient c = _api.As(ben);
        Assert.Equal([shared], (await (await c.GetAsync("/api/v1/houses")).Read<List<HouseDto>>()).Select(h => h.Id));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.GetAsync($"/api/v1/houses/{secret}")));
        foreach (string path in new[] { "/api/v1/people", "/api/v1/calendar" + Period, "/api/v1/summary", "/api/v1/ledger" + Period, "/api/v1/money" + Period, $"/api/v1/houses/{shared}/bookings/{here.Id}/person", $"/api/v1/houses/{shared}/bookings" })
        {
            using HttpResponseMessage r = await c.GetAsync(path);
            string body = await r.Content.ReadAsStringAsync();
            Assert.True(r.IsSuccessStatusCode, path);
            Assert.DoesNotContain(secret.ToString(), body, StringComparison.Ordinal);
            Assert.DoesNotContain(there.Id.ToString(), body, StringComparison.Ordinal);
            Assert.DoesNotContain("2026-02-10", body, StringComparison.Ordinal);
        }
        // Anna owns both, and still cannot join a guest of theirs with a guest of hers.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(anna).Post($"/api/v1/houses/{shared}/bookings/{here.Id}/same-person", new SamePersonInput(there.Id))));
        // Ben deletes the guest. What Anna keeps elsewhere stays.
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(c.DeleteAsync($"/api/v1/houses/{shared}/bookings/{here.Id}/person")));
        Assert.Equal("Gina Guest", Assert.Single(await StaysAsync(anna, secret)).GuestName);
        Assert.NotEqual("Gina Guest", Assert.Single(await StaysAsync(anna, shared)).GuestName);
    }

    [Fact]
    public async Task Whoever_helps_goes_on_helping_and_a_helper_can_become_an_owner()
    {
        string anna = New("anna"), ben = New("ben"), cleaner = New("cleaner");
        Guid house = await HouseAsync(anna, "Sea View"), other = await HouseAsync(anna, "Other");
        await BookAsync(anna, house, new(2026, 3, 16), "Gina Guest");
        await _api.HelpAsync(anna, cleaner, HouseRole.Cleaner, house);
        await _api.HelpAsync(anna, ben, HouseRole.Coordinator, house);
        await _api.TeamRound();

        await ShareAsync(anna, ben, house);

        AssignedHouseDto place = Assert.Single(await (await _api.As(cleaner, "member").GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>());
        Assert.Equal(house, place.Id);
        Assert.Single(await (await _api.As(cleaner, "member").GetAsync("/api/v1/assigned/cleanings" + Period)).Read<List<AssignedCleaningDto>>());
        Assert.Empty(await (await _api.As(ben).GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>());
        TeamPersonDto seen = Assert.Single((await TeamAsync(ben)).People);
        Assert.Equal((cleaner, (Guid?)(await ReadAsync(ben, house)).Ownership), (seen.Name, seen.Ownership));
        // Ben takes the cleaner off. At Anna's own house nobody he named can work, and he cannot put them there.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(ben).Put($"/api/v1/team/people/{seen.Id}", new TeamPersonInput("x", [new(other, HouseRole.Cleaner, false, false)]))));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(_api.As(ben).DeleteAsync($"/api/v1/team/people/{seen.Id}")));
        Assert.Empty(await (await _api.As(cleaner, "member").GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>());
        // Ben invites a helper to their house, and Anna sees them.
        string helper = New("coordinator");
        await _api.HelpAsync(ben, helper, HouseRole.Coordinator, house);
        Assert.Contains((await TeamAsync(anna)).People, p => p.Name == helper && p.Ownership == seen.Ownership);
    }

    [Fact]
    public async Task Whoever_is_removed_sees_nothing_from_the_next_request_on()
    {
        string anna = New("anna"), ben = New("ben"), carl = New("carl");
        Guid house = await HouseAsync(anna, "Sea View");
        await ShareAsync(anna, ben, house);
        await ShareAsync(anna, carl, house);
        // What the one who goes has opened for others: a second account of their own, and a code for the support.
        string second = New("carl-again");
        await (await _api.As(carl).Post("/api/v1/team/invitations", new InvitationInput(second + "@mail.test", null, HouseRole.Coordinator, [house], true, true))).Read<InvitationDto>();
        string token = _api.Mail.Invited[^1].Token;
        string code = (await (await _api.As(carl).Post("/api/v1/support/visits", new AllowSupportInput([house], 72))).Read<SupportAllowedDto>()).Code;
        HouseDto now = await ReadAsync(carl, house);
        Assert.Equal(now.Ownership, (await ReadAsync(anna, house)).Ownership);
        OwnershipDto seen = Assert.Single((await TeamAsync(ben)).Ownerships);
        Assert.Equal(3, seen.Owners.Count);
        Guid Of(string user) => seen.Owners.Single(o => o.Email == user + "@mail.test").Id;

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(_api.As(ben).DeleteAsync("/api/v1/team/co-owners/" + Of(carl))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(New("stranger")).DeleteAsync("/api/v1/team/co-owners/" + Of(carl))));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(_api.As(anna).DeleteAsync("/api/v1/team/co-owners/" + Of(carl))));
        foreach (string path in new[] { $"/api/v1/houses/{house}", $"/api/v1/houses/{house}/bookings", $"/api/v1/codes/{house}" })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(carl).GetAsync(path)));
        }
        Assert.Empty(await AsUserAsync(carl, db => db.Houses.Where(h => h.Id == house).ToListAsync()));

        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(second, token));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(New("staff"), "operator").Post("/api/v1/support/desk", new SupportCodeInput(code))));

        // The one who manages goes too: the other takes over, and cannot go while alone.
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(_api.As(anna).DeleteAsync("/api/v1/team/co-owners/" + Of(anna))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(anna).GetAsync($"/api/v1/houses/{house}")));
        Assert.True((await ReadAsync(ben, house)).Manages);
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(_api.As(ben).DeleteAsync("/api/v1/team/co-owners/" + Of(ben))));
        await ShareAsync(ben, anna, house);
        Assert.Equal((true, false), ((await ReadAsync(ben, house)).Manages, (await ReadAsync(anna, house)).Manages));
    }

    [Fact]
    public async Task An_owner_who_deletes_their_account_leaves_the_shared_house_whole()
    {
        string anna = New("anna"), ben = New("ben");
        Guid house = await HouseAsync(anna, "Sea View"), alone = await HouseAsync(anna, "Alone");
        await FillAsync(anna, house, new(2026, 4, 1));
        await ShareAsync(anna, ben, house);
        string[] texts = await TextsAsync(ben, house);

        Assert.Empty(await LeaveAsync(anna));

        Assert.Equal(texts, await TextsAsync(ben, house));
        Assert.True((await ReadAsync(ben, house)).Manages);
        Assert.Equal(ben + "@mail.test", Assert.Single(Assert.Single((await TeamAsync(ben)).Ownerships).Owners).Email);
        await _api.Db(async db =>
        {
            Assert.False(await db.Houses.AnyAsync(h => h.Id == alone));
            Assert.False(await db.CoOwners.AnyAsync(c => c.UserId == "user-" + anna));
        });

        // Ben is the last. With him the house goes, and the key of what they owned together.
        string owner = (await ReadAsync(ben, house)).Ownership!.Value.ToString();
        Assert.Equal([owner], await LeaveAsync(ben));
        Assert.Equal([owner], await LeaveAsync(ben));
        await _api.Db(async db => Assert.False(await db.Houses.AnyAsync(h => h.Id == house) || await db.CoOwners.AnyAsync(c => c.OwnerId == owner) || await db.Invitations.AnyAsync(i => i.OwnerId == owner)));
    }

    private Task<int> GiveAsync(string user, Guid house, string to) =>
        AsUserAsync(user, db => db.Database.SqlQuery<int>($"SELECT give_houses({new[] { house }}, {to}) AS \"Value\"").SingleAsync());

    private static async Task<PostgresException> RefusedAsync<T>(Func<Task<T>> what, string why)
    {
        PostgresException e = await Assert.ThrowsAsync<PostgresException>(what);
        Assert.Equal(why, e.SqlState);
        return e;
    }

    /// <returns>The owners that ended with them.</returns>
    private async Task<IReadOnlyList<string>> LeaveAsync(string user)
    {
        IReadOnlyList<string> ended = [];
        await _api.Do<IForgetsPeople>(async l =>
        {
            Assert.Null(await l.ForgetAsync("user-" + user, default));
            ended = await l.EndedAsync("user-" + user, default);
        });
        return ended;
    }

    [Fact]
    public async Task The_copy_of_each_has_the_shared_house_and_no_number_of_the_other()
    {
        string anna = New("anna"), ben = New("ben");
        Guid house = await HouseAsync(anna, "Mill");
        await BookAsync(anna, house, new DateOnly(2026, 2, 1), "Olga");
        await ShareAsync(anna, ben, house);
        string helper = New("helper");
        await _api.HelpAsync(anna, helper, HouseRole.Coordinator, house);
        foreach (string one in new[] { anna, ben })
        {
            HttpClient c = _api.As(one);
            MaintenanceSaved made = await (await c.Post($"/api/v1/houses/{house}/maintenance", new MaintenanceInput("Lamp", MaintenanceCategory.Repair, MaintenancePriority.Low, new DateOnly(2026, 3, 1), MaintenanceStatus.Planned, null, null, null, null, Recurrence.None, null))).Read<MaintenanceSaved>();
            (await c.Post($"/api/v1/houses/{house}/maintenance/{made.Task.Id}/notes", new TaskNoteInput("Seen by " + one))).EnsureSuccessStatusCode();
            (await c.Post("/api/v1/support/visits", new AllowSupportInput([house], 1))).EnsureSuccessStatusCode();
            await (await c.Post("/api/v1/team/invitations", new InvitationInput(New("carl") + "@mail.test", null, HouseRole.Cleaner, [house], false, false))).Read<InvitationDto>();
        }
        (await _api.As(helper, "member").Post($"/api/v1/assigned/houses/{house}/problems", new ProblemInput("Broken lamp", null, false))).EnsureSuccessStatusCode();
        foreach ((string one, string other) in new[] { (anna, ben), (ben, anna) })
        {
            using HttpResponseMessage r = await _api.As(one).PostAsync("/api/v1/own-data", null);
            string copy = await r.Content.ReadAsStringAsync();
            Assert.Contains("Olga", copy, StringComparison.Ordinal);
            Assert.Contains($"\"authorId\":\"{other}@mail.test\"", copy, StringComparison.Ordinal);
            Assert.Contains($"\"createdBy\":\"{helper}@mail.test\"", copy, StringComparison.Ordinal);
            Assert.Contains("\"authorId\":\"You\"", copy, StringComparison.Ordinal);
            Assert.DoesNotContain("user-" + other, copy, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_database_gives_a_house_only_to_people_among_whom_its_owners_are()
    {
        string anna = New("anna"), ben = New("ben"), eve = New("eve");
        Guid house = await HouseAsync(anna, "Sea View"), evil = await HouseAsync(eve, "Evil");
        await ShareAsync(eve, ben, evil);
        string theirs = (await ReadAsync(eve, evil)).Ownership!.Value.ToString();

        // To people among whom its owner is not, to one of them alone, and to nobody.
        foreach (string to in new[] { theirs, "user-" + ben, Guid.NewGuid().ToString() })
        {
            await RefusedAsync(() => GiveAsync(anna, house, to), PostgresErrorCodes.RaiseException);
        }
        // Back to one of the owners alone, which would take it from the other.
        await RefusedAsync(() => GiveAsync(eve, evil, "user-" + eve), PostgresErrorCodes.RaiseException);
        // Ben owns it too and does not manage it, and Anna has nothing to do with it.
        Assert.Equal(0, await GiveAsync(ben, evil, theirs));
        Assert.Equal(0, await GiveAsync(anna, evil, theirs));
        // Without the function nobody writes an owner at all.
        await RefusedAsync(() => AsUserAsync(eve, db => db.Houses.Where(h => h.Id == evil).ExecuteUpdateAsync(u => u.SetProperty(h => h.OwnerId, theirs))), PostgresErrorCodes.InsufficientPrivilege);
        // Nobody makes themselves an owner.
        await Assert.ThrowsAsync<DbUpdateException>(() => AsUserAsync(eve, db =>
        {
            db.CoOwners.Add(new CoOwner { Id = Guid.NewGuid(), OwnerId = theirs, UserId = "user-" + eve, Email = "x" });
            return db.SaveChangesAsync();
        }));
        await RefusedAsync(() => AsUserAsync(ben, db => db.CoOwners.ExecuteUpdateAsync(u => u.SetProperty(c => c.Manages, true))), PostgresErrorCodes.InsufficientPrivilege);
        await RefusedAsync(() => AsUserAsync(ben, db => db.CoOwners.ExecuteDeleteAsync()), PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task An_invitation_works_once_for_its_address_and_only_from_whoever_manages()
    {
        string anna = New("anna"), ben = New("ben"), eve = New("eve");
        Guid house = await HouseAsync(anna, "Sea View"), own = await HouseAsync(ben, "Own"), alone = await HouseAsync(anna, "Alone");
        string token = await InviteAsync(anna, ben, house);
        Assert.NotEqual(HttpStatusCode.OK, await AcceptAsync(eve, token));
        Assert.Equal(HttpStatusCode.OK, await AcceptAsync(ben, token));
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(eve, token));
        HttpClient c = _api.As(anna);
        // Already one, other owners at once, and a house of someone else.
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(c.Post("/api/v1/team/invitations", new InvitationInput(ben + "@mail.test", null, HouseRole.CoOwner, [house], false, false))));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(c.Post("/api/v1/team/invitations", new InvitationInput(eve + "@mail.test", null, HouseRole.CoOwner, [house, alone], false, false))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.Post("/api/v1/team/invitations", new InvitationInput(eve + "@mail.test", null, HouseRole.CoOwner, [own], false, false))));
        // A second house goes to the same two, and not to a second group of them.
        await ShareAsync(anna, ben, alone);
        OwnershipDto both = Assert.Single((await TeamAsync(ben)).Ownerships);
        Assert.Equal(new[] { house, alone }.Order(), both.HouseIds.Order());

        // Whoever invited manages it no longer: the invitation is worth nothing.
        string late = await InviteAsync(anna, eve, house);
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(c.DeleteAsync("/api/v1/team/co-owners/" + both.Owners.Single(o => o.Manages).Id)));
        Assert.Equal(HttpStatusCode.NotFound, await AcceptAsync(eve, late));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_api.As(eve).GetAsync($"/api/v1/houses/{house}")));
    }

    [Fact]
    public async Task A_house_comes_off_the_platforms_before_it_gets_a_new_owner_and_goes_back_on_after()
    {
        string anna = New("anna"), ben = New("ben");
        Guid house = await HouseAsync(anna, "Sea View");
        HttpClient c = _api.As(anna);
        string channel = $"/api/v1/houses/{house}/channel";
        await (await c.PostAsync(channel, null)).Read<ChannelStatusDto>();
        await _api.Round();
        string property = "";
        await _api.Db(async db => property = (await db.Channels.SingleAsync(l => l.HouseId == house)).PropertyId!);
        var invitation = new InvitationInput(ben + "@mail.test", null, HouseRole.CoOwner, [house], false, false);
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(c.Post("/api/v1/team/invitations", invitation)));
        // No program can do it in between either.
        string both = Guid.NewGuid().ToString();
        await _api.Db(db =>
        {
            db.CoOwners.Add(new CoOwner { Id = Guid.NewGuid(), OwnerId = both, UserId = "user-" + anna, Email = "x", Manages = true, AddedAt = _api.Time.Now });
            return db.SaveChangesAsync();
        });
        Assert.Contains("still sell", (await RefusedAsync(() => GiveAsync(anna, house, both), PostgresErrorCodes.RaiseException)).MessageText, StringComparison.Ordinal);
        await _api.Db(db => db.CoOwners.Where(o => o.OwnerId == both).ExecuteDeleteAsync());

        Assert.True((int)await StatusAsync(c.DeleteAsync(channel)) < 300);
        await _api.Round();
        string token = await InviteAsync(anna, ben, house);
        // On again after the invitation was sent: whoever accepts is told.
        await (await c.PostAsync(channel, null)).Read<ChannelStatusDto>();
        await _api.Round();
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(ben, token));
        Assert.Null((await ReadAsync(anna, house)).Ownership);
        Assert.True((int)await StatusAsync(c.DeleteAsync(channel)) < 300);
        await _api.Round();
        Assert.Equal(HttpStatusCode.OK, await AcceptAsync(ben, token));

        // The old place goes, and the new owners get one of their own, which either of them opens.
        await _api.Db(async db => Assert.Contains(property, await db.ChannelLeftovers.Select(l => l.ExternalId).ToListAsync()));
        await (await _api.As(ben).PostAsync(channel, null)).Read<ChannelStatusDto>();
        await _api.Round();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(_api.As(ben).PostAsync(channel + "/link", null)));
        await _api.Db(async db =>
        {
            ChannelLink now = await db.Channels.SingleAsync(l => l.HouseId == house);
            Assert.NotEqual(property, now.PropertyId);
            Assert.NotNull(now.PropertyId);
            Assert.Equal([(await db.Houses.SingleAsync(h => h.Id == house)).OwnerId], await db.ChannelOwners.Where(o => db.Houses.Any(h => h.Id == house && h.OwnerId == o.OwnerId)).Select(o => o.OwnerId).ToListAsync());
        });
        // A third owner joins without that: the owners are the same group.
        await ShareAsync(anna, New("carl"), house);
    }
}
