// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Leaving;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>The support looks at a house only while its owner lets them, sees nothing of any person, and every look is noted.</summary>
public sealed class SupportTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private static string New(string name) => name + "-" + Guid.NewGuid().ToString("N")[..8];

    private HttpClient Staff(string name) => api.As(name, "operator");

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> sent)
    {
        using HttpResponseMessage r = await sent;
        return r.StatusCode;
    }

    /// <summary>A house in which everything that is about a person, or secret, says so.</summary>
    private async Task<Guid> HouseAsync(string owner)
    {
        HttpClient c = api.As(owner);
        HouseDto house = await (await c.Post("/api/v1/houses", new HouseInput("Sea View", "Secret Road 1", "SECRET1", PropertyType.Flat, Tenure.Freehold, 2, 987_654m, null, RentalMode.ShortLet, 120m, null,
            "Secret remark", City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens", ContactEmail: "secret@mail.test", ContactPhone: "+30 210 7654321"))).Read<HouseDto>();
        string at = "/api/v1/houses/" + house.Id;
        // The clock of the database decides what is recent.
        DateOnly from = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);
        await (await c.Post(at + "/bookings", new BookingInput("Secret Guest", from, from.AddDays(3), 2, BookingChannel.Direct, 333m, 11m, BookingStatus.Confirmed, "Secret wish", new StayContactInput("secret@guest.test", "+447700900123")))).Read<BookingDto>();
        MaintenanceSaved task = await (await c.Post(at + "/maintenance", new MaintenanceInput(
            "Secret work", MaintenanceCategory.Repair, MaintenancePriority.Urgent, from, MaintenanceStatus.Planned, "Secret Ltd", 456_789m, null, null, Recurrence.None, "Secret place"))).Read<MaintenanceSaved>();
        await (await c.Post($"{at}/maintenance/{task.Task.Id}/notes", new TaskNoteInput("Secret word"))).Read<TaskNoteDto>();
        await (await c.Post(at + "/ledger", new LedgerInput(from.AddDays(-20), LedgerKind.Expense, LedgerCategory.Utilities, 50m, "Secret bill"))).Read<LedgerDto>();
        await (await c.Post(at + "/facts", new FactInput("Secret fact", null, null, null, FactAudience.Anyone))).Read<FactDto>();
        await (await c.Post("/api/v1/codes/" + house.Id, new CodeInput("Secret door", "Secret4711"))).Read<CodeDto>();
        await api.Db(async db =>
        {
            db.Reviews.Add(new Review { Id = "review-" + house.Id, HouseId = house.Id, Platform = "Airbnb", GuestName = "Secret Guest", Text = "Secret praise", Score = 9m, WrittenAt = DateTimeOffset.UtcNow, SortedAt = DateTimeOffset.UtcNow, ReplyError = "It could not be posted. Secret answer" });
            // What a platform says can repeat what it was sent.
            db.Channels.Add(new ChannelLink { HouseId = house.Id, State = ChannelLinkState.Closed, SendError = "Channex refused it (422). address: Secret Road 1", ReceiveError = "Channex did not accept 1 of the values: Secret Guest" });
            db.ChannelAccounts.Add(new ChannelAccount { HouseId = house.Id, ExternalId = "account-" + house.Id, Platform = "Airbnb", SeenAt = DateTimeOffset.UtcNow, Error = "Its bookings could not be read. Secret Guest" });
            await db.SaveChangesAsync();
        });
        return house.Id;
    }

    private async Task<SupportAllowedDto> AllowAsync(string owner, params Guid[] houses)
    {
        // The database compares with its own clock.
        api.Time.Now = DateTimeOffset.UtcNow;
        return await (await api.As(owner).Post("/api/v1/support/visits", new AllowSupportInput(houses, 1))).Read<SupportAllowedDto>();
    }

    private async Task<OpenVisitDto> OpenAsync(string staff, string code) => await (await Staff(staff).Post("/api/v1/support/desk", new SupportCodeInput(code))).Read<OpenVisitDto>();

    private async Task<List<SupportVisitDto>> VisitsAsync(string owner) => await (await api.As(owner).GetAsync("/api/v1/support/visits")).Read<List<SupportVisitDto>>();

    private async Task<T> AsTeamAsync<T>(string user, Func<TeamDbContext, Task<T>> what)
    {
        await using AsyncServiceScope scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<DatabaseSession>().ActAs("user-" + user);
        return await what(scope.ServiceProvider.GetRequiredService<TeamDbContext>());
    }

    [Fact]
    public async Task The_support_sees_how_the_house_is_doing_and_nothing_of_any_person_and_the_owner_sees_each_look()
    {
        string owner = New("owner"), staff = New("staff");
        Guid house = await HouseAsync(owner), other = await HouseAsync(owner);
        SupportAllowedDto allowed = await AllowAsync(owner, house);
        Assert.Matches("^[2-9B-Z]{4}-[2-9B-Z]{4}-[2-9B-Z]{4}$", allowed.Code);
        Assert.False(allowed.Visit.CodeUsed);

        // As someone types it who heard it on the phone.
        OpenVisitDto visit = await OpenAsync(staff, allowed.Code.ToLowerInvariant().Replace('-', ' '));
        Assert.Equal([new OpenVisitHouseDto(house, "Sea View")], visit.Houses);
        using HttpResponseMessage r = await Staff(staff).GetAsync($"/api/v1/support/desk/{visit.Id}/houses/{house}");
        string body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        foreach (string hidden in new[] { "secret", "4711", "987654", "456789", "447700900123", "7654321", "@", "user-" })
        {
            Assert.DoesNotContain(hidden, body, StringComparison.OrdinalIgnoreCase);
        }
        SupportHouseDto seen = System.Text.Json.JsonSerializer.Deserialize<SupportHouseDto>(body, ApiFactory.Json)!;
        Assert.Equal(("Sea View", "Athens", "EUR", 120m, true, true), (seen.Name, seen.City, seen.Currency, seen.NightlyRate, seen.HasContactEmail, seen.HasContactPhone));
        SupportStayDto stay = Assert.Single(seen.Stays);
        Assert.Equal((StayKind.Booking, 333m, 11m, false), (stay.Kind, stay.Amount, stay.Fees, stay.FromPlatform));
        Assert.Equal("Urgent", Assert.Single(seen.Tasks).Priority);
        Assert.Equal(50m, Assert.Single(seen.Money, m => m.Expenses > 0).Expenses);
        Assert.Equal(9m, Assert.Single(seen.Reviews).Score);
        Assert.Equal("It could not be posted", seen.Reviews[0].ReplyError);
        Assert.Equal(("Channex refused it (422)", "Channex did not accept 1 of the values"), (seen.Channel?.SendError, seen.Channel?.ReceiveError));
        Assert.Equal("Its bookings could not be read", Assert.Single(seen.Accounts).Error);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).GetAsync($"/api/v1/support/desk/{visit.Id}/houses/{other}")));
        Assert.Equal([visit.Id], (await (await Staff(staff).GetAsync("/api/v1/support/desk")).Read<List<OpenVisitDto>>()).Select(v => v.Id));
        SupportVisitDto noted = Assert.Single(await VisitsAsync(owner));
        Assert.True(noted.CodeUsed);
        Assert.Equal([house, null], noted.Looks.Select(l => l.HouseId));
        // A visit is no right to anything else.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).GetAsync($"/api/v1/houses/{house}")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).GetAsync($"/api/v1/codes/{house}")));
        Assert.Empty(await (await Staff(staff).GetAsync("/api/v1/assigned/houses")).Read<List<AssignedHouseDto>>());
    }

    [Fact]
    public async Task A_code_works_for_one_of_the_support_until_the_owner_or_the_time_ends_it()
    {
        string owner = New("owner"), staff = New("staff"), second = New("staff");
        Guid house = await HouseAsync(owner);
        SupportAllowedDto allowed = await AllowAsync(owner, house);
        // Owners and everyone else are no support, and the support's own houses are not visited.
        foreach (string role in new[] { "viewer", "member" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(api.As(New("x"), role).Post("/api/v1/support/desk", new SupportCodeInput(allowed.Code))));
        }
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(owner).Post("/api/v1/support/desk", new SupportCodeInput(allowed.Code))));
        foreach (string wrong in new[] { "", "BBBB-BBBB-BBBB", allowed.Code + "2", "'; DROP TABLE houses" })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).Post("/api/v1/support/desk", new SupportCodeInput(wrong))));
        }

        OpenVisitDto visit = await OpenAsync(staff, allowed.Code);
        string path = $"/api/v1/support/desk/{visit.Id}/houses/{house}";
        Assert.Equal(visit.Id, (await OpenAsync(staff, allowed.Code)).Id);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(second).Post("/api/v1/support/desk", new SupportCodeInput(allowed.Code))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(second).GetAsync(path)));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(Staff(staff).GetAsync(path)));

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(api.As(New("stranger")).DeleteAsync("/api/v1/support/visits/" + visit.Id)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(api.As(owner).DeleteAsync("/api/v1/support/visits/" + visit.Id)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).GetAsync(path)));
        Assert.Empty(await (await Staff(staff).GetAsync("/api/v1/support/desk")).Read<List<OpenVisitDto>>());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).Post("/api/v1/support/desk", new SupportCodeInput(allowed.Code))));

        // Over by itself, whatever this service thinks the time is.
        SupportAllowedDto late = await AllowAsync(owner, house);
        OpenVisitDto again = await OpenAsync(staff, late.Code);
        await api.Db(db => db.Database.ExecuteSqlAsync($"UPDATE support_visits SET created_at = now() - interval '2 hours', ends_at = now() - interval '1 second' WHERE id = {again.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).GetAsync($"/api/v1/support/desk/{again.Id}/houses/{house}")));
    }

    [Fact]
    public async Task The_database_itself_keeps_the_support_to_looking()
    {
        string owner = New("owner"), staff = New("staff");
        Guid house = await HouseAsync(owner);
        OpenVisitDto visit = await OpenAsync(staff, (await AllowAsync(owner, house)).Code);

        // Whatever a program would ask for in their name: nothing is found, nothing is changed, and no code of a door is given out.
        Assert.Empty(await AsTeamAsync(staff, db => db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM houses").ToListAsync()));
        Assert.Empty(await AsTeamAsync(staff, db => db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM house_codes").ToListAsync()));
        Guid code = Guid.Empty;
        await api.Db(async db => code = await db.Codes.Where(c => c.HouseId == house).Select(c => c.Id).SingleAsync());
        Assert.Empty(await AsTeamAsync(staff, db => db.Database.SqlQuery<string>($"SELECT to_jsonb(x)::text AS \"Value\" FROM team_code({code}) x WHERE to_jsonb(x) IS NOT NULL AND to_jsonb(x)::text <> 'null'").ToListAsync()));
        Assert.Equal(0, await AsTeamAsync(staff, db => db.Database.ExecuteSqlAsync($"UPDATE cleanings SET state = 'Done' WHERE house_id = {house}")));
        foreach (FormattableString sql in new FormattableString[]
        {
            $"UPDATE houses SET name = 'x' WHERE id = {house}", $"DELETE FROM bookings WHERE house_id = {house}", $"SELECT * FROM support_visits", $"SELECT * FROM support_looks",
            $"UPDATE support_visits SET ends_at = now() + interval '1 day'", $"DELETE FROM support_looks WHERE visit_id = {visit.Id}", $"SELECT code FROM house_codes",
        })
        {
            PostgresException e = await Assert.ThrowsAsync<PostgresException>(() => AsTeamAsync(staff, db => db.Database.ExecuteSqlAsync(sql)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, e.SqlState);
        }
        // The owner cannot make it longer than three days, nor remove what was noted.
        await using AsyncServiceScope scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<DatabaseSession>().ActAs("user-" + owner);
        RealEstateDbContext mine = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => mine.Database.ExecuteSqlAsync($"UPDATE support_visits SET ends_at = created_at + interval '4 days'"))).SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => mine.Database.ExecuteSqlAsync($"DELETE FROM support_looks"))).SqlState);
    }

    [Fact]
    public async Task Visits_end_with_a_new_owner_and_are_forgotten_after_a_year()
    {
        string owner = New("owner"), other = New("other"), staff = New("staff");
        Guid house = await HouseAsync(owner);
        OpenVisitDto visit = await OpenAsync(staff, (await AllowAsync(owner, house)).Code);
        await (await api.As(owner).Post("/api/v1/team/invitations", new InvitationInput(other + "@mail.test", null, HouseRole.CoOwner, [house], false, false))).Read<InvitationDto>();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(api.As(other, "member").Post("/api/v1/team/invitations/accept", new AcceptInput(api.Mail.Invited[^1].Token))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(staff).GetAsync($"/api/v1/support/desk/{visit.Id}/houses/{house}")));

        // Either of the owners allows it, and both see it. An owner who also works for the support cannot use it.
        SupportAllowedDto both = await AllowAsync(other, house);
        Assert.NotNull(both.Visit.Ownership);
        Assert.Contains(await VisitsAsync(owner), v => v.Id == both.Visit.Id);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(Staff(owner).Post("/api/v1/support/desk", new SupportCodeInput(both.Code))));

        await api.Db(db => db.Database.ExecuteSqlAsync($"UPDATE support_visits SET created_at = created_at - interval '400 days', ends_at = ends_at - interval '400 days' WHERE id = {visit.Id}"));
        await using AsyncServiceScope scope = api.Services.GetRequiredService<IServiceScopeFactory>().CreateWorkerScope();
        await ActivatorUtilities.CreateInstance<KeepingWork>(scope.ServiceProvider).RunAsync(default);
        await api.Db(async db =>
        {
            Assert.False(await db.SupportVisits.AnyAsync(v => v.Id == visit.Id) || await db.SupportLooks.AnyAsync(l => l.VisitId == visit.Id));
            Assert.True(await db.SupportVisits.AnyAsync(v => v.Id == both.Visit.Id));
        });
    }

    [Fact]
    public async Task What_makes_no_sense_is_refused()
    {
        string owner = New("owner");
        Guid house = await HouseAsync(owner), others = await HouseAsync(New("x"));
        HttpClient c = api.As(owner);
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(c.Post("/api/v1/support/visits", new AllowSupportInput([], 1))));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(c.Post("/api/v1/support/visits", new AllowSupportInput([house], 73))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(c.Post("/api/v1/support/visits", new AllowSupportInput([house, others], 1))));
        for (int i = 0; i < 5; i++)
        {
            await AllowAsync(owner, house);
        }
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(c.Post("/api/v1/support/visits", new AllowSupportInput([house], 1))));
    }
}
