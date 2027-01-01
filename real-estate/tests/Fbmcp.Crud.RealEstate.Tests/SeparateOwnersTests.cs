// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Fbmcp.Auth.Database.Tests;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Messages;
using Fbmcp.Crud.RealEstate.Api.Reviews;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

#pragma warning disable CA1001 // xUnit disposes it through IAsyncLifetime.
/// <summary>
/// Every call the API has, with a valid body, made by a user who is not the owner. A call that is not listed here fails
/// the test, so a new one cannot be forgotten.
/// </summary>
public sealed partial class SeparateOwnersTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string Period = "?from=2026-03-01&to=2026-05-01";

    /// <summary>Those that need no portal user. The booking platforms have a secret of their own, fbmcp-messages its certificate.</summary>
    private static readonly string[] Anonymous =
    [
        "GET health/live", "GET health/ready", "POST api/v1/channel-events",
        "GET internal/v1/message-threads/news", "POST internal/v1/message-threads/news/again", "POST internal/v1/message-threads/{id}/taken",
        "GET internal/v1/message-threads/{id}", "GET internal/v1/message-threads/{id}/messages", "GET internal/v1/message-threads/{id}/house",
    ];

    /// <summary>What counts for everyone and tells nothing of an owner. PermissionTests checks that only admins reach it.</summary>
    private static readonly string[] Installation = ["GET api/v1/ai/reviews", "PUT api/v1/ai/reviews"];

    /// <summary>The support's. SupportTests checks that they open nothing without the owner's code.</summary>
    private static readonly string[] Support = ["GET api/v1/support/desk", "POST api/v1/support/desk", "GET api/v1/support/desk/{visit:guid}/houses/{house:guid}"];

    private readonly ChannelApi _api = new(false, ("Messages", "true"), ("Reviews", "true"));

    public Task InitializeAsync() => _api.InitializeAsync();

    public Task DisposeAsync() => ((IAsyncLifetime)_api).DisposeAsync();

    /// <summary>One thing of each kind.</summary>
    private sealed record Things(Guid House, Guid Booking, Guid Tenancy, Guid Task, Guid Entry, Guid Fact, string Review, string Thread, string Request, Guid Person, Guid Invitation, string Token, Guid Code, Guid Cleaning, Guid Visit, Guid CoOwner)
    {
        public static Things Nobodys() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "no-review", "no-thread", "no-request", Guid.NewGuid(), Guid.NewGuid(), new string('A', 43), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    }

    /// <summary>What each call needs: its address, made from the things it is about, and its body.</summary>
    private static readonly Dictionary<string, (Func<Things, string> Path, Func<Things, object?>? Body)> Calls = new(StringComparer.Ordinal)
    {
        ["GET api/v1/houses"] = (_ => "/api/v1/houses", null),
        ["POST api/v1/houses"] = (_ => "/api/v1/houses", _ => NewHouse("Another one")),
        ["GET api/v1/houses/{id:guid}"] = (t => At(t), null),
        ["PUT api/v1/houses/{id:guid}"] = (t => At(t), _ => NewHouse("Renamed")),
        ["DELETE api/v1/houses/{id:guid}"] = (t => At(t), null),
        ["GET api/v1/houses/{id:guid}/summary"] = (t => At(t, "summary"), null),
        ["GET api/v1/houses/{houseId:guid}/bookings"] = (t => At(t, "bookings"), null),
        ["POST api/v1/houses/{houseId:guid}/bookings"] = (t => At(t, "bookings"), _ => Stay(new(2027, 1, 1))),
        ["PUT api/v1/houses/{houseId:guid}/bookings/{id:guid}"] = (t => At(t, "bookings", t.Booking), _ => Stay(new(2026, 4, 1))),
        ["DELETE api/v1/houses/{houseId:guid}/bookings/{id:guid}"] = (t => At(t, "bookings", t.Booking), null),
        ["GET api/v1/houses/{houseId:guid}/bookings/{id:guid}/contact"] = (t => At(t, "bookings", t.Booking, "contact"), null),
        ["GET api/v1/houses/{houseId:guid}/bookings/{id:guid}/person"] = (t => At(t, "bookings", t.Booking, "person"), null),
        ["DELETE api/v1/houses/{houseId:guid}/bookings/{id:guid}/person"] = (t => At(t, "bookings", t.Booking, "person"), null),
        ["POST api/v1/houses/{houseId:guid}/bookings/{id:guid}/same-person"] = (t => At(t, "bookings", t.Booking, "same-person"), t => new SamePersonInput(t.Tenancy)),
        ["POST api/v1/houses/{houseId:guid}/bookings/{id:guid}/other-person"] = (t => At(t, "bookings", t.Booking, "other-person"), null),
        ["GET api/v1/houses/{houseId:guid}/tenancies"] = (t => At(t, "tenancies"), null),
        ["POST api/v1/houses/{houseId:guid}/tenancies"] = (t => At(t, "tenancies"), _ => Let(new(2028, 1, 1))),
        ["PUT api/v1/houses/{houseId:guid}/tenancies/{id:guid}"] = (t => At(t, "tenancies", t.Tenancy), _ => Let(new(2026, 6, 1))),
        ["DELETE api/v1/houses/{houseId:guid}/tenancies/{id:guid}"] = (t => At(t, "tenancies", t.Tenancy), null),
        ["POST api/v1/houses/{houseId:guid}/tenancies/{id:guid}/rents"] = (t => At(t, "tenancies", t.Tenancy, "rents"), _ => new RentPaidInput(new(2026, 6, 1))),
        ["GET api/v1/houses/{houseId:guid}/tenancies/{id:guid}/contact"] = (t => At(t, "tenancies", t.Tenancy, "contact"), null),
        ["GET api/v1/houses/{houseId:guid}/tenancies/{id:guid}/person"] = (t => At(t, "tenancies", t.Tenancy, "person"), null),
        ["DELETE api/v1/houses/{houseId:guid}/tenancies/{id:guid}/person"] = (t => At(t, "tenancies", t.Tenancy, "person"), null),
        ["POST api/v1/houses/{houseId:guid}/tenancies/{id:guid}/same-person"] = (t => At(t, "tenancies", t.Tenancy, "same-person"), t => new SamePersonInput(t.Booking)),
        ["POST api/v1/houses/{houseId:guid}/tenancies/{id:guid}/other-person"] = (t => At(t, "tenancies", t.Tenancy, "other-person"), null),
        ["GET api/v1/houses/{houseId:guid}/prices"] = (t => At(t, "prices") + Period, null),
        ["PUT api/v1/houses/{houseId:guid}/prices"] = (t => At(t, "prices"), _ => new PricesInput(new(2026, 7, 1), new(2026, 7, 5), NightsOfWeek.All, 150m, 2)),
        ["GET api/v1/houses/{houseId:guid}/maintenance"] = (t => At(t, "maintenance"), null),
        ["POST api/v1/houses/{houseId:guid}/maintenance"] = (t => At(t, "maintenance"), _ => Work()),
        ["PUT api/v1/houses/{houseId:guid}/maintenance/{id:guid}"] = (t => At(t, "maintenance", t.Task), _ => Work()),
        ["DELETE api/v1/houses/{houseId:guid}/maintenance/{id:guid}"] = (t => At(t, "maintenance", t.Task), null),
        ["GET api/v1/houses/{houseId:guid}/ledger"] = (t => At(t, "ledger"), null),
        ["POST api/v1/houses/{houseId:guid}/ledger"] = (t => At(t, "ledger"), _ => Money()),
        ["PUT api/v1/houses/{houseId:guid}/ledger/{id:guid}"] = (t => At(t, "ledger", t.Entry), _ => Money()),
        ["DELETE api/v1/houses/{houseId:guid}/ledger/{id:guid}"] = (t => At(t, "ledger", t.Entry), null),
        ["GET api/v1/houses/{houseId:guid}/facts"] = (t => At(t, "facts"), null),
        ["POST api/v1/houses/{houseId:guid}/facts"] = (t => At(t, "facts"), _ => Fact()),
        ["PUT api/v1/houses/{houseId:guid}/facts/{id:guid}"] = (t => At(t, "facts", t.Fact), _ => Fact()),
        ["DELETE api/v1/houses/{houseId:guid}/facts/{id:guid}"] = (t => At(t, "facts", t.Fact), null),
        ["GET api/v1/houses/{houseId:guid}/channel"] = (t => At(t, "channel"), null),
        ["POST api/v1/houses/{houseId:guid}/channel"] = (t => At(t, "channel"), null),
        ["DELETE api/v1/houses/{houseId:guid}/channel"] = (t => At(t, "channel"), null),
        ["POST api/v1/houses/{houseId:guid}/channel/link"] = (t => At(t, "channel/link"), null),
        ["POST api/v1/houses/{houseId:guid}/channel/check"] = (t => At(t, "channel/check"), null),
        ["POST api/v1/houses/{houseId:guid}/channel/requests/{requestId}/answer"] = (t => At(t, "channel/requests", t.Request, "answer"), _ => new ChannelAnswerInput(false, DeclineReason.NotAGoodFit)),
        ["GET api/v1/houses/{houseId:guid}/maintenance/{id:guid}/notes"] = (t => At(t, "maintenance", t.Task, "notes"), null),
        ["POST api/v1/houses/{houseId:guid}/maintenance/{id:guid}/notes"] = (t => At(t, "maintenance", t.Task, "notes"), _ => new TaskNoteInput("Ask first.")),
        ["POST api/v1/own-data"] = (_ => "/api/v1/own-data", null),
        ["GET api/v1/keeping-periods"] = (_ => "/api/v1/keeping-periods", null),
        ["GET api/v1/team"] = (_ => "/api/v1/team", null),
        ["PUT api/v1/team/people/{id:guid}"] = (t => "/api/v1/team/people/" + t.Person, t => new TeamPersonInput("Renamed", [new(t.House, HouseRole.Coordinator, true, true)])),
        ["DELETE api/v1/team/people/{id:guid}"] = (t => "/api/v1/team/people/" + t.Person, null),
        ["POST api/v1/team/invitations"] = (_ => "/api/v1/team/invitations", t => new InvitationInput("new@mail.test", null, HouseRole.Cleaner, [t.House], false, false)),
        ["DELETE api/v1/team/invitations/{id:guid}"] = (t => "/api/v1/team/invitations/" + t.Invitation, null),
        ["POST api/v1/team/invitations/accept"] = (_ => "/api/v1/team/invitations/accept", t => new AcceptInput(t.Token)),
        ["DELETE api/v1/team/co-owners/{id:guid}"] = (t => "/api/v1/team/co-owners/" + t.CoOwner, null),
        ["GET api/v1/support/visits"] = (_ => "/api/v1/support/visits", null),
        ["POST api/v1/support/visits"] = (_ => "/api/v1/support/visits", t => new AllowSupportInput([t.House], 1)),
        ["DELETE api/v1/support/visits/{id:guid}"] = (t => "/api/v1/support/visits/" + t.Visit, null),
        ["GET api/v1/team/code-views"] = (_ => "/api/v1/team/code-views", null),
        ["GET api/v1/codes/{houseId:guid}"] = (t => $"/api/v1/codes/{t.House}", null),
        ["POST api/v1/codes/{houseId:guid}"] = (t => $"/api/v1/codes/{t.House}", _ => new CodeInput("Gate", "4711")),
        ["PUT api/v1/codes/{houseId:guid}/{id:guid}"] = (t => $"/api/v1/codes/{t.House}/{t.Code}", _ => new CodeInput("Gate", "4711")),
        ["DELETE api/v1/codes/{houseId:guid}/{id:guid}"] = (t => $"/api/v1/codes/{t.House}/{t.Code}", null),
        ["GET api/v1/cleanings"] = (_ => "/api/v1/cleanings" + Period, null),
        ["PUT api/v1/cleanings/{id:guid}/done"] = (t => $"/api/v1/cleanings/{t.Cleaning}/done", _ => new DoneInput(true)),
        ["GET api/v1/summary"] = (_ => "/api/v1/summary", null),
        ["GET api/v1/calendar"] = (_ => "/api/v1/calendar" + Period, null),
        ["GET api/v1/maintenance"] = (_ => "/api/v1/maintenance?doneSince=2020-01-01", null),
        ["GET api/v1/tenancies"] = (_ => "/api/v1/tenancies", null),
        ["GET api/v1/people"] = (_ => "/api/v1/people", null),
        ["GET api/v1/ledger"] = (_ => "/api/v1/ledger" + Period, null),
        ["GET api/v1/money"] = (_ => "/api/v1/money" + Period, null),
        ["GET api/v1/reviews"] = (_ => "/api/v1/reviews", null),
        ["GET api/v1/reviews/summary"] = (_ => "/api/v1/reviews/summary", null),
        ["PUT api/v1/reviews/{id}/topics"] = (t => $"/api/v1/reviews/{t.Review}/topics", _ => new ReviewTopicsInput([new("wifi", true)])),
        ["POST api/v1/reviews/{id}/seen"] = (t => $"/api/v1/reviews/{t.Review}/seen", null),
        ["PUT api/v1/reviews/{id}/reply"] = (t => $"/api/v1/reviews/{t.Review}/reply", _ => new ReviewReplyInput("Thank you.")),
        ["POST api/v1/reviews/{id}/reply"] = (t => $"/api/v1/reviews/{t.Review}/reply", _ => new ReviewReplyInput("Thank you.")),
        ["DELETE api/v1/reviews/{id}/reply"] = (t => $"/api/v1/reviews/{t.Review}/reply", null),
        ["GET api/v1/message-threads/owners"] = (_ => "/api/v1/message-threads/owners", null),
        ["GET api/v1/message-threads/status"] = (_ => "/api/v1/message-threads/status", null),
        // Another owner's conversations and stays are left out of the list.
        ["GET api/v1/message-threads/stays"] = (t => $"/api/v1/message-threads/stays?id={t.Thread}", null),
        ["POST api/v1/message-threads/check"] = (_ => "/api/v1/message-threads/check", null),
        ["POST api/v1/message-threads/{id}/messages"] = (t => $"/api/v1/message-threads/{t.Thread}/messages", _ => new WriteInput("Hello")),
        ["GET api/v1/message-threads/{id}/file"] = (t => $"/api/v1/message-threads/{t.Thread}/file?path=attachments/photo-1", null),
    };

    /// <summary>What someone calls who helps at the house. For its owner these are empty or not there, as for everyone else.</summary>
    private static readonly Dictionary<string, (Func<Things, string> Path, Func<Things, object?>? Body)> CallsOfHelpers = new(StringComparer.Ordinal)
    {
        ["GET api/v1/assigned/houses"] = (_ => "/api/v1/assigned/houses", null),
        ["GET api/v1/assigned/cleanings"] = (_ => "/api/v1/assigned/cleanings" + Period, null),
        ["PUT api/v1/assigned/cleanings/{id:guid}/done"] = (t => $"/api/v1/assigned/cleanings/{t.Cleaning}/done", _ => new DoneInput(true)),
        ["POST api/v1/assigned/houses/{houseId:guid}/problems"] = (t => $"/api/v1/assigned/houses/{t.House}/problems", _ => new ProblemInput("The tap drips", null, true)),
        ["GET api/v1/assigned/notices"] = (_ => "/api/v1/assigned/notices", null),
        ["POST api/v1/assigned/notices/seen"] = (_ => "/api/v1/assigned/notices/seen", _ => new SeenInput(new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero))),
        ["GET api/v1/assigned/stays"] = (_ => "/api/v1/assigned/stays" + Period, null),
        ["GET api/v1/assigned/stays/{id:guid}/contact"] = (t => $"/api/v1/assigned/stays/{t.Booking}/contact", null),
        ["GET api/v1/assigned/codes"] = (_ => "/api/v1/assigned/codes", null),
        ["POST api/v1/assigned/codes/{id:guid}/view"] = (t => $"/api/v1/assigned/codes/{t.Code}/view", null),
        ["GET api/v1/assigned/tasks"] = (_ => "/api/v1/assigned/tasks", null),
        ["POST api/v1/assigned/houses/{houseId:guid}/tasks"] = (t => $"/api/v1/assigned/houses/{t.House}/tasks", _ => new AssignedTaskInput("Cut the hedge", MaintenanceCategory.Garden, MaintenancePriority.Low, new(2026, 4, 1), null, null)),
        ["POST api/v1/assigned/tasks/{id:guid}/done"] = (t => $"/api/v1/assigned/tasks/{t.Task}/done", null),
        ["GET api/v1/assigned/tasks/{id:guid}/notes"] = (t => $"/api/v1/assigned/tasks/{t.Task}/notes", null),
        ["POST api/v1/assigned/tasks/{id:guid}/notes"] = (t => $"/api/v1/assigned/tasks/{t.Task}/notes", _ => new TaskNoteInput("Done on Monday.")),
    };

    [Fact]
    public async Task No_call_shows_or_changes_anything_of_another_owner()
    {
        List<string> routes = [.. Routes().Where(r => !r.Open).Select(r => r.Call).Where(c => c.Contains(" api/", StringComparison.Ordinal))];
        Assert.Equal(Calls.Keys.Concat(CallsOfHelpers.Keys).Concat(Installation).Concat(Support).Order(StringComparer.Ordinal), routes.Order(StringComparer.Ordinal));

        HttpClient alice = _api.As("alice"), bob = _api.As("bob");
        Things hers = await Make(alice, "alice"), his = await Make(bob, "bob");
        string before = await Rows(hers.House);
        Assert.Contains("user-alice", before, StringComparison.Ordinal);

        var wrong = new List<string>();
        foreach ((string call, (Func<Things, string> path, Func<Things, object?>? body)) in Calls.Concat(CallsOfHelpers).OrderBy(c => Turn(c.Key)))
        {
            int ids = Parameter().Count(call);
            (HttpStatusCode Status, string Body) stolen = await Send(bob, call, path(hers), body?.Invoke(hers));
            Expect(call, stolen, ids > 0);
            // Exactly what is said about something that nobody has, so that nobody learns that it exists.
            if (ids > 0 && stolen != await Send(bob, call, path(Things.Nobodys()), body?.Invoke(hers)))
            {
                wrong.Add($"{call} tells that it exists: {stolen}");
            }
            // Through a house of his own.
            Things mixed = hers with { House = his.House };
            Expect(call + " (his house)", await Send(bob, call, path(mixed), body?.Invoke(hers)), ids > 1);
        }

        void Expect(string call, (HttpStatusCode Status, string Body) got, bool hidden)
        {
            if ((hidden && got.Status != HttpStatusCode.NotFound) || (int)got.Status >= 500 || got.Body.Contains("alice", StringComparison.OrdinalIgnoreCase)
                || got.Body.Contains(hers.House.ToString(), StringComparison.Ordinal))
            {
                wrong.Add($"{call}: {got}");
            }
        }

        // What another owner has can also be named in a body or a query.
        foreach ((string call, object? body) in ((string, object?)[])[
            ($"POST {At(his, "bookings", (await Make(bob, "bob-two", his.House)).Booking, "same-person")}", new SamePersonInput(hers.Tenancy)),
            ($"GET /api/v1/reviews?houseId={hers.House}", null),
            ($"GET /api/v1/reviews/summary?houseId={hers.House}", null)])
        {
            Expect(call, await Send(bob, call, call.Split(' ')[1], body), true);
        }
        Assert.Equal("[]", (await Send(bob, "GET stays", "/api/v1/message-threads/stays?bookingId=" + hers.Booking, null)).Body);

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal(before, await Rows(hers.House));

        // The helper of one owner is a stranger to the other.
        HttpClient helper = _api.As("helper-of-alice", "member"), stranger = _api.As("helper-of-bob", "member");
        foreach ((string call, (Func<Things, string> path, Func<Things, object?>? body)) in Calls.Concat(CallsOfHelpers).OrderBy(c => Turn(c.Key)))
        {
            Expect(call + " (another helper)", await Send(stranger, call, path(hers), body?.Invoke(hers)), Parameter().Count(call) > 0 && call is not ("PUT api/v1/team/people/{id:guid}" or "DELETE api/v1/team/co-owners/{id:guid}"));
            if (Calls.ContainsKey(call) && Parameter().Count(call) > 0)
            {
                // What owners call, nobody else can, not even the one who helps at the house.
                Expect(call + " (her helper)", await Send(helper, call, path(hers), body?.Invoke(hers)) is var got && got.Status == HttpStatusCode.Forbidden ? (HttpStatusCode.NotFound, "") : got, true);
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal(before, await Rows(hers.House));
        foreach ((string call, (Func<Things, string> path, Func<Things, object?>? body)) in CallsOfHelpers)
        {
            (HttpStatusCode Status, string Body) got = await Send(helper, call, path(hers), body?.Invoke(hers));
            if ((int)got.Status is not (>= 200 and < 300) || got.Body == "[]" != call is "GET api/v1/assigned/notices")
            {
                wrong.Add($"{call} by her helper: {got}");
            }
        }

        // The same calls work for the owner, so it was not the call that was wrong.
        foreach ((string call, (Func<Things, string> path, Func<Things, object?>? body)) in Calls.OrderBy(c => Turn(c.Key)))
        {
            (HttpStatusCode Status, string Body) got = await Send(alice, call, path(hers), body?.Invoke(hers));
            if ((int)got.Status is not (>= 200 and < 300 or 409))
            {
                wrong.Add($"{call} by the owner: {got}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task Only_the_listed_calls_are_open_and_those_of_services_only_to_them()
    {
        Assert.Equal(Anonymous.Order(StringComparer.Ordinal), Routes().Where(r => r.Open).Select(r => r.Call).Order(StringComparer.Ordinal));
        HttpClient nobody = _api.CreateClient(), user = _api.As("alice"), outside = _api.CreateClient();
        outside.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
        foreach (string call in Routes().Select(r => r.Call).Where(c => !c.Contains(" health/", StringComparison.Ordinal)))
        {
            string path = "/" + Parameter().Replace(call.Split(' ')[1], m => m.Value.Contains(":guid", StringComparison.Ordinal) ? Guid.Empty.ToString() : "x");
            bool service = call.Contains(" internal/", StringComparison.Ordinal), webhook = path == "/api/v1/channel-events";
            Assert.True((await Send(nobody, call, path, new { })).Status == (service || webhook ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized), call);
            Assert.True((await Send(outside, call, path, new { })).Status == (webhook ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden), call);
            if (service)
            {
                Assert.True((await Send(user, call, path, new { })).Status == HttpStatusCode.Forbidden, call);
            }
        }
    }

    /// <summary>The same without this service's code: a query that forgets its filter gets nobody else's rows.</summary>
    [Fact]
    public async Task The_database_itself_keeps_the_owners_apart()
    {
        await Make(_api.As("alice"), "Alice");
        await Make(_api.As("bob"), "Bob");
        await _api.Db(db => db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO channel_owners (owner_id, group_id) VALUES ('user-alice', 'a'), ('user-bob', 'b') ON CONFLICT DO NOTHING;
             INSERT INTO channel_leftovers (kind, external_id, owner_id, attempts) VALUES ('Group', 'c', 'user-alice', 0), ('Group', 'd', 'user-bob', 0);
             INSERT INTO night_prices (house_id, night, price) SELECT id, date '2026-08-01', 90 FROM houses;
             INSERT INTO review_mentions (review_id, topic, good) SELECT id, 'location', true FROM reviews;
             INSERT INTO code_views (id, house_id, code_id, user_id, at) SELECT gen_random_uuid(), house_id, c.id, m.user_id, now() FROM house_codes c JOIN house_members m USING (house_id);
             INSERT INTO notices (id, house_id, cleaning_id, user_id, kind, leaves_on, created_at) SELECT gen_random_uuid(), c.house_id, c.id, m.user_id, 'New', leaves_on, now() FROM cleanings c JOIN house_members m USING (house_id);
             INSERT INTO cleaning_wishes (house_id, quiet, asked_at) SELECT id, false, now() FROM houses ON CONFLICT DO NOTHING;
             INSERT INTO channel_changes (house_id, kind, "from", "to", routine, needs_reading, attempts) SELECT id, 'Nights', date '2026-08-01', date '2026-08-02', false, false, 0 FROM houses;
             INSERT INTO ended_owners (owner_id, user_id, at) VALUES ('user-alice', 'user-alice', now()), ('user-bob', 'user-bob', now());
             INSERT INTO support_visits (id, owner_id, code_hash, allowed_by, created_at, ends_at) SELECT id, owner_id, sha256(id::text::bytea), owner_id, now(), now() + interval '1 hour' FROM houses;
             INSERT INTO support_visit_houses (visit_id, house_id) SELECT id, id FROM houses;
             INSERT INTO support_looks (id, visit_id, owner_id, house_id, at) SELECT id, id, owner_id, id, now() FROM houses;
             """));
        await _api.Db(async db =>
        {
            db.CoOwners.AddRange(new[] { "user-alice", "user-bob" }.Select(u => new CoOwner { Id = Guid.NewGuid(), OwnerId = u, UserId = "someone", Email = "x", Manages = true, AddedAt = _api.Time.Now }));
            await db.SaveChangesAsync();
        });
        var checks = new RowRuleChecks(_api.Database);

        Assert.Equal(["__EFMigrationsHistory", "ai_choice", "channel_budgets", "channel_progress"], await checks.CommonTablesAsync());
        Assert.Empty(await checks.FaultsAsync("user-alice", "user-bob"));
        Assert.Empty(await checks.TeamFaultsAsync("user-helper-of-alice", "user-alice"));
    }

    private IEnumerable<(string Call, bool Open)> Routes() =>
        _api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().SelectMany(e =>
            (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => ($"{m} {e.RoutePattern.RawText!.TrimStart('/').TrimEnd('/')}",
                e.Metadata.GetMetadata<IAllowAnonymous>() is not null || e.Metadata.GetMetadata<IAuthorizeData>() is null)));

    /// <summary>What deletes comes last, and the house after everything in it.</summary>
    /// <summary>A guest's details go before the stay itself, and the houses last.</summary>
    private static int Turn(string call) => !call.StartsWith("DELETE", StringComparison.Ordinal) || call.EndsWith("/person", StringComparison.Ordinal) ? 0 : call.EndsWith("/houses/{id:guid}", StringComparison.Ordinal) ? 2 : 1;

    private static string At(Things t, params object[] rest) => string.Join('/', [$"/api/v1/houses/{t.House}", .. rest]);

    private static async Task<(HttpStatusCode Status, string Body)> Send(HttpClient c, string call, string path, object? body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(call.Split(' ')[0]), path);
        if (body is not null && request.Method != HttpMethod.Get)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, ApiFactory.Json), System.Text.Encoding.UTF8, "application/json");
        }
        using HttpResponseMessage r = await c.SendAsync(request);
        return (r.StatusCode, Trace().Replace(await r.Content.ReadAsStringAsync(), ""));
    }

    private static HouseInput NewHouse(string name) => new(name, "1 Shore Road", null, PropertyType.Flat, Tenure.Freehold, 2, null, null, RentalMode.ShortLet, 120m, null, null,
        City: "Athens", Country: "Greece", Currency: "EUR", MinNights: 2, MaxGuests: 4, TimeZone: "Europe/Athens", ContactEmail: "host@example.test", ContactPhone: "+30 210 0000000");

    private static BookingInput Stay(DateOnly from, string guest = "Somebody Else") => new(guest, from, from.AddDays(4), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, null);

    private static TenancyInput Let(DateOnly from, string tenant = "Somebody Else") => new(tenant, from, from.AddMonths(3), 900m, null, 1, null);

    private static MaintenanceInput Work(string title = "Paint") => new(title, MaintenanceCategory.Repair, MaintenancePriority.Normal, new(2026, 4, 1), MaintenanceStatus.Planned, null, null, null, null, Recurrence.None, null);

    private static LedgerInput Money(string text = "Bill") => new(new(2026, 4, 1), LedgerKind.Expense, LedgerCategory.Utilities, 50m, text);

    private static FactInput Fact(string text = "Parking is free.") => new(text, null, null, null, FactAudience.Anyone);

    /// <summary>A house that a platform sells, with one of everything.</summary>
    private async Task<Things> Make(HttpClient c, string name, Guid? within = null)
    {
        Guid house = within ?? (await (await c.Post("/api/v1/houses", NewHouse("House of " + name))).Read<HouseDto>()).Id;
        string at = "/api/v1/houses/" + house;
        DateOnly from = within is null ? new(2026, 4, 1) : new(2026, 5, 1);
        BookingDto booking = await (await c.Post(at + "/bookings", Stay(from, "Guest of " + name))).Read<BookingDto>();
        if (within is not null)
        {
            return Things.Nobodys() with { House = house, Booking = booking.Id };
        }
        TenancyDto tenancy = await (await c.Post(at + "/tenancies", Let(new(2026, 6, 1), "Tenant of " + name))).Read<TenancyDto>();
        MaintenanceSaved task = await (await c.Post(at + "/maintenance", Work("Task of " + name))).Read<MaintenanceSaved>();
        await (await c.Post($"{at}/maintenance/{task.Task.Id}/notes", new TaskNoteInput("Note of " + name))).Read<TaskNoteDto>();
        LedgerDto entry = await (await c.Post(at + "/ledger", Money("Bill of " + name))).Read<LedgerDto>();
        FactDto fact = await (await c.Post(at + "/facts", Fact("Fact of " + name))).Read<FactDto>();
        await (await c.PostAsync(at + "/channel", null)).Read<ChannelStatusDto>();
        await _api.Round();
        string property = "";
        await _api.Do<RealEstateDbContext>(async db => property = (await db.Channels.FirstAsync(x => x.HouseId == house)).PropertyId!);
        _api.Channex.Link("AirBNB", active: true, "Payout Amount", property);
        await _api.Round();
        string helper = "helper-of-" + name.ToLowerInvariant();
        await _api.HelpAsync(name.ToLowerInvariant(), helper, HouseRole.Coordinator, house, contacts: true, codes: true);
        InvitationDto invitation = await (await c.Post("/api/v1/team/invitations", new InvitationInput("late@mail.test", "Late", HouseRole.Cleaner, [house], false, false))).Read<InvitationDto>();
        string token = _api.Mail.Invited[^1].Token;
        TeamDto team = await (await c.GetAsync("/api/v1/team")).Read<TeamDto>();
        CodeDto code = await (await c.Post("/api/v1/codes/" + house, new CodeInput("Door of " + name, "1234"))).Read<CodeDto>();
        var cleaning = new Cleaning { Id = Guid.CreateVersion7(), HouseId = house, StayId = booking.Id, ArrivesOn = booking.CheckIn, LeavesOn = booking.CheckOut };
        DateTimeOffset now = _api.Time.Now;
        string thread = _api.Channex.Talk(property, "Guest of " + name), request = _api.Channex.Ask(property, "reservation_request", new JsonObject(), now);
        string review = _api.Channex.Review(property, "Lovely, says the guest of " + name, now.AddDays(-1));
        await _api.Do<RealEstateDbContext>(async db =>
        {
            db.Reviews.Add(new Review { Id = review, HouseId = house, Platform = "Airbnb", Text = "Lovely, says the guest of " + name, WrittenAt = now.AddDays(-1), SortedAt = now, Urgent = true });
            db.MessageThreads.Add(new MessageThread { Id = thread, HouseId = house, Version = 1 });
            db.ChannelRequests.Add(new ChannelRequest { Id = request, HouseId = house, Kind = ChannelRequestKind.Booking, GuestName = "Guest of " + name, CheckIn = new(2027, 5, 1), CheckOut = new(2027, 5, 4), MadeAt = now });
            db.Cleanings.Add(cleaning);
            await db.SaveChangesAsync();
        });
        SupportAllowedDto visit = await (await c.Post("/api/v1/support/visits", new AllowSupportInput([house], 1))).Read<SupportAllowedDto>();
        // Someone with whom they own another house, which is then no house of this test.
        Guid shared = (await (await c.Post("/api/v1/houses", NewHouse("Shared"))).Read<HouseDto>()).Id;
        await (await c.Post("/api/v1/team/invitations", new InvitationInput("partner-of-" + name.ToLowerInvariant() + "@mail.test", null, HouseRole.CoOwner, [shared], false, false))).Read<InvitationDto>();
        (await _api.As("partner-of-" + name.ToLowerInvariant(), "member").Post("/api/v1/team/invitations/accept", new AcceptInput(_api.Mail.Invited[^1].Token))).EnsureSuccessStatusCode();
        Guid partner = (await (await c.GetAsync("/api/v1/team")).Read<TeamDto>()).Ownerships.Single().Owners.Single(o => !o.You).Id;
        return new Things(house, booking.Id, tenancy.Id, task.Task.Id, entry.Id, fact.Id, review, thread, request, team.People.Single().Id, invitation.Id, token, code.Id, cleaning.Id, visit.Visit.Id, partner);
    }

    /// <summary>Every row of every table that is about Alice or her house, whatever the table.</summary>
    private async Task<string> Rows(Guid house)
    {
        var all = new List<string>();
        await _api.Do<RealEstateDbContext>(async db =>
        {
            foreach (string table in db.Model.GetEntityTypes().Select(t => t.GetTableName()!).Distinct().Order(StringComparer.Ordinal))
            {
#pragma warning disable EF1002 // The names come from the model.
                all.AddRange(await db.Database.SqlQueryRaw<string>(
                    $"SELECT '{table} ' || to_jsonb(t)::text AS \"Value\" FROM {table} t WHERE to_jsonb(t)::text ILIKE '%alice%' OR to_jsonb(t)::text LIKE {{0}} ORDER BY 1", $"%{house}%").ToListAsync());
#pragma warning restore EF1002
            }
        });
        Assert.True(all.Select(r => r.Split(' ')[0]).Distinct().Count() >= 12, string.Join('\n', all));
        return string.Join('\n', all);
    }

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    [GeneratedRegex("""("traceId":"[^"]*")""")]
    private static partial Regex Trace();
}
