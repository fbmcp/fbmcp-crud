// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>Many houses, more than one worker, long lists, and the calls Channex allows.</summary>
public sealed class ChannelLimitTests
{
    private static readonly DateOnly Today = new(2026, 3, 15);

    private static DateOnly D(int days) => Today.AddDays(days);

    private static BookingInput Stay(int from, int to) => new("Ada", D(from), D(to), 2, BookingChannel.Direct, 500m, 0m, BookingStatus.Confirmed, null);

    private static async Task On(ChannelApi api, Func<HttpClient, Task> test)
    {
        await api.InitializeAsync();
        try
        {
            await test(api.As("host"));
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }

    /// <summary>Houses that are for sale, without the calls that takes.</summary>
    private static async Task<Guid[]> Live(ChannelApi api, int count)
    {
        Guid[] ids = [.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())];
        await api.Do<RealEstateDbContext>(async db =>
        {
            for (int i = 0; i < count; i++)
            {
                db.Houses.Add(new House
                {
                    Id = ids[i],
                    OwnerId = "user-host",
                    Name = $"House {i}",
                    Address = "1 Shore Road",
                    RentalMode = RentalMode.ShortLet,
                    NightlyRate = 100m,
                    Currency = "EUR",
                    TimeZone = "Europe/Athens",
                    CreatedAt = api.Time.Now,
                    UpdatedAt = api.Time.Now,
                });
                db.Channels.Add(new ChannelLink
                {
                    HouseId = ids[i],
                    State = ChannelLinkState.Open,
                    PropertyId = P(i),
                    RoomTypeId = "r" + i,
                    RatePlanId = "t" + i,
                    LiveAt = api.Time.Now,
                    NextFullAt = api.Time.Now.AddDays(1),
                    CreatedAt = api.Time.Now,
                });
                api.Channex.Properties[P(i)] = [];
                api.Channex.RoomTypes["r" + i] = [];
                api.Channex.RatePlans["t" + i] = [];
            }
            await db.SaveChangesAsync();
        });
        return ids;
    }

    private static string P(int i) => "p" + i;

    private static Task<HttpResponseMessage> Announce(ChannelApi api, string body)
    {
        HttpClient channex = api.CreateClient();
        channex.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
        channex.DefaultRequestHeaders.Add(ChannelEndpoints.SecretHeader, ChannelApi.Secret);
        return channex.PostAsync("/api/v1/channel-events", new StringContent(body, Encoding.UTF8, "application/json"));
    }

    private static async Task<ChannelStatusDto> Status(HttpClient c, Guid house) => await (await c.GetAsync($"/api/v1/houses/{house}/channel")).Read<ChannelStatusDto>();

    [Fact]
    public Task Several_workers_never_send_for_the_same_house_and_a_slow_one_holds_up_nobody()
    {
        var api = new ChannelApi();
        return On(api, async c =>
        {
            Guid[] houses = await Live(api, 12);
            foreach (Guid h in houses)
            {
                await c.Post($"/api/v1/houses/{h}/bookings", Stay(20, 22));
            }
            // The first call hangs until all the others are done.
            var others = new TaskCompletionSource();
            int calls = 0, done = 0;
            api.Channex.During = async _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    await others.Task.WaitAsync(TimeSpan.FromSeconds(20));
                }
                else if (Interlocked.Increment(ref done) == houses.Length - 1)
                {
                    others.SetResult();
                }
            };
            int[] sent = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => api.Send()));
            Assert.Equal(houses.Length, sent.Sum());
            Assert.Equal(houses.Length, api.Channex.Calls.Count);
            Assert.All(Enumerable.Range(0, houses.Length), i => Assert.Equal(0, api.Channex.Free[(P(i), D(20))]));
        });
    }

    [Fact]
    public Task A_worker_that_died_gives_its_house_back_after_a_while()
    {
        var api = new ChannelApi();
        return On(api, async c =>
        {
            Guid h = (await Live(api, 1))[0];
            await c.Post($"/api/v1/houses/{h}/bookings", Stay(20, 22));
            await api.Do<ChannelClaims>(async x => Assert.Equal(h, await x.TakeAsync(CancellationToken.None)));
            Assert.Equal(0, await api.Send());
            api.Time.Now += TimeSpan.FromMinutes(5);
            Assert.Equal(1, await api.Send());
        });
    }

    [Fact]
    public Task One_houses_failures_stop_nobody_but_many_in_a_row_stop_all_calls_for_a_while()
    {
        var api = new ChannelApi();
        return On(api, async c =>
        {
            Guid[] houses = await Live(api, 10);
            foreach (Guid h in houses)
            {
                await c.Post($"/api/v1/houses/{h}/bookings", Stay(20, 22));
            }
            int n = 0;
            api.Channex.Fail = _ => ++n == 1 ? StandInChannex.Answer(HttpStatusCode.InternalServerError) : null;
            await api.Send();
            Assert.Equal(9, api.Channex.Free.Count / 2);
            Assert.Single(await Task.WhenAll(houses.Select(h => Status(c, h))), s => s.Error is not null);

            foreach (Guid h in houses)
            {
                await c.Post($"/api/v1/houses/{h}/bookings", Stay(30, 31));
            }
            api.Channex.Calls.Clear();
            api.Channex.Fail = _ => StandInChannex.Answer(HttpStatusCode.InternalServerError);
            await api.Send();
            Assert.Equal(5, api.Channex.Calls.Count);
            api.Channex.Fail = null;
            Assert.Equal(0, await api.Send());
            api.Time.Now += TimeSpan.FromMinutes(1);
            await api.Send();
            Assert.All(Enumerable.Range(0, 10), i => Assert.Equal((0, 0), (api.Channex.Free[(P(i), D(20))], api.Channex.Free[(P(i), D(30))])));
        });
    }

    [Fact]
    public Task The_calls_are_counted_for_all_copies_and_the_daily_repeat_leaves_room_for_taken_nights()
    {
        var api = new ChannelApi(false, ("CallsPerMinute", "12"));
        return On(api, async c =>
        {
            Guid[] houses = await Live(api, 10);
            api.Time.Now += TimeSpan.FromDays(1);
            await api.Read();
            await api.Do<ChannelUpkeep>(u => u.DailyAsync(CancellationToken.None));
            await api.Send();
            // 12 a minute: 4 at once and 8 more within the minute. The daily repeat leaves a third of them free.
            Assert.Equal(2, api.Channex.Calls.Count(x => x.StartsWith("POST", StringComparison.Ordinal)));
            await c.Post($"/api/v1/houses/{houses[9]}/bookings", Stay(20, 22));
            await api.Send();
            Assert.Equal(0, api.Channex.Free[(P(9), D(20))]);
            Assert.Equal(3, api.Channex.Calls.Count(x => x.StartsWith("POST", StringComparison.Ordinal)));

            // Another copy, or this one after a restart, goes on counting from there.
            await api.Do<IServiceScopeFactory>(async scopes =>
            {
                var other = new ChannelCalls(scopes, new ChannexOptions { CallsPerMinute = 12 }, api.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ChannelCalls>.Instance);
                await other.TakeAsync(CallKind.Other, CancellationToken.None);
                Assert.True((await Assert.ThrowsAsync<ChannexException>(() => other.TakeAsync(CallKind.Other, CancellationToken.None))).NotSent);
                await other.TakeAsync(CallKind.Bookings, CancellationToken.None);
            });
            for (int i = 0; i < 12; i++)
            {
                api.Time.Now += TimeSpan.FromMinutes(1);
                await api.Read();
                await api.Send();
            }
            await api.Do<RealEstateDbContext>(async db => Assert.False(await db.ChannelChanges.AnyAsync()));
            Assert.Equal(20 + 1, api.Channex.Calls.Count(x => x.StartsWith("POST", StringComparison.Ordinal)));
        });
    }

    [Fact]
    public Task Bookings_are_saved_also_when_no_call_is_left_to_acknowledge_them()
    {
        var api = new ChannelApi(false, ("BookingCallsPerMinute", "30"));
        return On(api, async _ =>
        {
            await Live(api, 3);
            for (int i = 0; i < 250; i++)
            {
                api.Channex.Sell(P(i % 3), "b" + i, D(i), D(i + 1));
            }
            await api.Read();
            await api.Do<RealEstateDbContext>(async db => Assert.Equal(250, await db.Bookings.CountAsync()));
            Assert.InRange(api.Channex.Waiting, 235, 249);
            for (int i = 0; i < 60 && api.Channex.Waiting > 0; i++)
            {
                api.Time.Now += TimeSpan.FromSeconds(61);
                await api.Read();
            }
            Assert.Equal(0, api.Channex.Waiting);
            await api.Do<RealEstateDbContext>(async db => Assert.Equal(250, await db.Bookings.CountAsync()));
        });
    }

    [Fact]
    public Task An_announcement_looks_only_where_something_happened()
    {
        var api = new ChannelApi();
        return On(api, async c =>
        {
            Guid[] houses = await Live(api, 3);
            await api.Read();
            await api.Do<RealEstateDbContext>(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.ReadPages, 50)));
            api.Channex.Sell(P(1), "x", D(5), D(8));
            api.Channex.Sell(P(2), "y", D(5), D(8));
            Assert.Equal(HttpStatusCode.NoContent, (await Announce(api, """{"event":"booking","property_id":"p1","payload":{}}""")).StatusCode);
            await api.Do<ChannelReader>(r => r.RunAsync(CancellationToken.None));
            Assert.Single(await (await c.GetAsync($"/api/v1/houses/{houses[1]}/bookings")).Items<BookingDto>());
            Assert.Empty(await (await c.GetAsync($"/api/v1/houses/{houses[2]}/bookings")).Items<BookingDto>());

            // One that names no house of ours, or cannot be read, asks for all.
            await Announce(api, "not json");
            await api.Do<ChannelReader>(r => r.RunAsync(CancellationToken.None));
            Assert.Single(await (await c.GetAsync($"/api/v1/houses/{houses[2]}/bookings")).Items<BookingDto>());

            await api.Do<ChannelUpkeep>(u => u.AccountsAsync(CancellationToken.None));
            api.Channex.Link("BookingCom", active: true, null, P(0));
            await Announce(api, """{"event":"new_channel","property_id":"p0"}""");
            api.Channex.Calls.Clear();
            await api.Do<ChannelUpkeep>(u => u.AccountsAsync(CancellationToken.None));
            Assert.Equal("Booking.com", Assert.Single((await Status(c, houses[0])).Accounts).Platform);
            Assert.Equal(2, api.Channex.Calls.Count);
        });
    }

    [Fact]
    public Task Long_lists_of_accounts_and_requests_are_read_to_their_end()
    {
        var api = new ChannelApi();
        return On(api, async _ =>
        {
            await Live(api, 260);
            for (int i = 0; i < 260; i++)
            {
                api.Channex.Link("AirBNB", active: true, "Payout Amount", P(i));
                for (int k = 0; k < 2; k++)
                {
                    api.Channex.Ask(P(i), "inquiry", new JsonObject { ["booking_details"] = new JsonObject { ["guest_name"] = "Bo" } }, api.Time.Now.AddMinutes(-i));
                }
            }
            string answered = api.Channex.Ask(P(0), "inquiry", new JsonObject { ["booking_details"] = new JsonObject() }, api.Time.Now.AddHours(-20));
            await api.Round();
            async Task<(int Accounts, int Requests)> Saved()
            {
                (int, int) n = default;
                await api.Do<RealEstateDbContext>(async db => n = (await db.ChannelAccounts.CountAsync(), await db.ChannelRequests.CountAsync()));
                return n;
            }
            Assert.Equal((260, 521), await Saved());

            // A list that breaks off in the middle removes nothing.
            api.Time.Now += TimeSpan.FromMinutes(1);
            int pages = 0;
            api.Channex.Fail = call => call is "GET channels" or "GET live_feed" && ++pages % 2 == 0 ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
            await api.Round();
            Assert.Equal((260, 521), await Saved());
            api.Channex.Fail = null;

            // Between two full readings only the newest are read, and what was answered there goes away.
            api.Time.Now += TimeSpan.FromMinutes(1);
            await api.Round();
            api.Channex.Events[answered]["attributes"]!["payload"]!["resolved"] = true;
            string late = api.Channex.Ask(P(5), "inquiry", new JsonObject { ["booking_details"] = new JsonObject() }, api.Time.Now.AddSeconds(5));
            api.Channex.Calls.Clear();
            api.Time.Now += TimeSpan.FromSeconds(60);
            await api.Do<RealEstateDbContext>(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, api.Time.Now)
                .SetProperty(p => p.RequestsFullAt, api.Time.Now.AddHours(1))));
            await api.Do<ChannelUpkeep>(u => u.RequestsAsync(CancellationToken.None));
            Assert.Equal(3, api.Channex.Calls.Count);
            await api.Do<RealEstateDbContext>(async db => Assert.True(await db.ChannelRequests.AnyAsync(r => r.Id == late)));
            api.Time.Now += TimeSpan.FromHours(1);
            await api.Do<ChannelUpkeep>(u => u.RequestsAsync(CancellationToken.None));
            Assert.Equal((260, 521), await Saved());

            string gone = api.Channex.Accounts.Keys.First();
            api.Channex.Accounts.Remove(gone);
            await api.Round();
            Assert.Equal(259, (await Saved()).Accounts);
        });
    }

    /// <summary>What the loops that read do in one tick. Nothing is asked for that is not due.</summary>
    private static async Task Tick(ChannelApi api)
    {
        await api.Do<ChannelReader>(r => r.RunAsync(CancellationToken.None));
        await api.Do<ChannelUpkeep>(async u =>
        {
            await u.AccountsAsync(CancellationToken.None);
            await u.RequestsAsync(CancellationToken.None);
        });
        await api.Do<ChannelReviews>(r => r.RunAsync(CancellationToken.None));
    }

    private static JsonObject Question() => new() { ["booking_details"] = new JsonObject { ["guest_name"] = "Bo" } };

    [Fact]
    public Task Without_news_Channex_is_asked_once_a_day_only()
    {
        var api = new ChannelApi(false, ("Reviews", "true"));
        return On(api, async _ =>
        {
            await Live(api, 2);
            api.Channex.Link("AirBNB", active: true, "Payout Amount", P(0));
            for (int i = 0; i < 5; i++)
            {
                await Tick(api);
                api.Time.Now += TimeSpan.FromMinutes(1);
            }
            // The reviews of an account are read again an hour after it was linked.
            api.Time.Now += TimeSpan.FromMinutes(60);
            await Tick(api);
            api.Channex.Calls.Clear();
            for (int i = 0; i < 22 * 6; i++)
            {
                api.Time.Now += TimeSpan.FromMinutes(10);
                await Tick(api);
            }
            Assert.Empty(api.Channex.Calls);
            // What was never announced is found then.
            api.Channex.Sell(P(1), "lost", D(5), D(8));
            string asked = api.Channex.Ask(P(0), "inquiry", Question(), api.Time.Now);
            api.Time.Now += TimeSpan.FromHours(2);
            await Tick(api);
            Assert.Equal(0, api.Channex.Waiting);
            Assert.Single(api.Channex.Calls, x => x == "GET booking_revisions/feed");
            await api.Do<RealEstateDbContext>(async db => Assert.Equal(asked, (await db.ChannelRequests.SingleAsync()).Id));
        });
    }

    [Fact]
    public Task What_could_not_be_received_is_looked_for_again_without_an_announcement()
    {
        var api = new ChannelApi();
        return On(api, async _ =>
        {
            await Live(api, 2);
            await Tick(api);
            string refused = api.Channex.Sell(P(0), "x", D(5), D(8));
            api.Channex.Fail = call => call == $"POST booking_revisions/{refused}/ack" ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
            api.Time.Now += TimeSpan.FromSeconds(1);
            await Announce(api, """{"event":"booking","property_id":"p0"}""");
            api.Time.Now += TimeSpan.FromSeconds(1);
            await Tick(api);
            Assert.Equal(1, api.Channex.Waiting);
            api.Channex.Fail = null;
            api.Channex.Calls.Clear();
            api.Time.Now += TimeSpan.FromMinutes(9);
            await Tick(api);
            Assert.Empty(api.Channex.Calls);
            api.Time.Now += TimeSpan.FromMinutes(1);
            await Tick(api);
            Assert.Equal(0, api.Channex.Waiting);
            api.Channex.Calls.Clear();
            api.Time.Now += TimeSpan.FromMinutes(11);
            await Tick(api);
            Assert.Empty(api.Channex.Calls);
        });
    }

    [Fact]
    public Task A_request_that_reaches_the_list_after_its_announcement_is_found_and_one_that_is_over_goes_without_a_call()
    {
        var api = new ChannelApi();
        return On(api, async _ =>
        {
            async Task<int> Waiting()
            {
                int n = 0;
                await api.Do<RealEstateDbContext>(async db => n = await db.ChannelRequests.CountAsync());
                return n;
            }
            await Live(api, 1);
            api.Channex.Link("AirBNB", active: true, "Payout Amount", P(0));
            await Tick(api);
            api.Time.Now += TimeSpan.FromMinutes(5);
            await Tick(api);
            await Announce(api, """{"event":"inquiry","property_id":"p0"}""");
            await Tick(api);
            Assert.Equal(0, await Waiting());
            api.Channex.Ask(P(0), "inquiry", Question(), api.Time.Now);
            api.Time.Now += TimeSpan.FromMinutes(1);
            await Tick(api);
            Assert.Equal(1, await Waiting());

            // The daily reading would find it over too, so that one is put off.
            await api.Do<RealEstateDbContext>(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsNextAt, api.Time.Now.AddDays(9))));
            api.Time.Now += TimeSpan.FromHours(24);
            api.Channex.Calls.Clear();
            await api.Do<ChannelUpkeep>(u => u.RequestsAsync(CancellationToken.None));
            Assert.Equal(0, await Waiting());
            Assert.Empty(api.Channex.Calls);
        });
    }

    [Fact]
    public Task A_failed_import_is_tried_again_without_an_announcement()
    {
        var api = new ChannelApi();
        return On(api, async c =>
        {
            Guid h = (await Live(api, 1))[0];
            api.Channex.Link("BookingCom", active: true, null, P(0));
            api.Channex.Fail = x => x.Contains("load_future", StringComparison.Ordinal) ? StandInChannex.Answer(HttpStatusCode.UnprocessableEntity) : null;
            await Tick(api);
            Assert.NotNull(Assert.Single((await Status(c, h)).Accounts).Error);
            api.Channex.Fail = null;
            api.Time.Now += TimeSpan.FromMinutes(5);
            await Tick(api);
            Assert.Null(Assert.Single((await Status(c, h)).Accounts).Error);
            api.Channex.Calls.Clear();
            api.Time.Now += TimeSpan.FromMinutes(6);
            await Tick(api);
            Assert.Empty(api.Channex.Calls);
        });
    }

    [Fact]
    public Task No_announcement_is_turned_away_however_many_come()
    {
        var api = new ChannelApi(false, ("RateLimit:ApiPerMinute", "2"));
        return On(api, async _ =>
        {
            for (int i = 0; i < 10; i++)
            {
                Assert.Equal(HttpStatusCode.NoContent, (await Announce(api, """{"event":"booking","property_id":"p0"}""")).StatusCode);
            }
        });
    }

    [Fact]
    public Task What_happened_while_the_program_did_not_run_is_read_when_it_starts()
    {
        var api = new ChannelApi();
        return On(api, async _ =>
        {
            await Live(api, 1);
            await Tick(api);
            api.Channex.Sell(P(0), "x", D(5), D(8));
            await Tick(api);
            Assert.Equal(1, api.Channex.Waiting);
            using ChannelWorker worker = ActivatorUtilities.CreateInstance<ChannelWorker>(api.Services);
            await worker.StartAsync(CancellationToken.None);
            for (int i = 0; i < 100 && api.Channex.Waiting > 0; i++)
            {
                await Task.Delay(200);
            }
            await worker.StopAsync(CancellationToken.None);
            Assert.Equal(0, api.Channex.Waiting);
        });
    }

    [Fact]
    public Task Without_a_house_on_the_platforms_nothing_is_ever_due()
    {
        var api = new ChannelApi();
        return On(api, async _ => Assert.Null(await Next(api)));
    }

    [Fact]
    public Task Nothing_looks_until_the_next_job_is_due()
    {
        var api = new ChannelApi(false, ("Reviews", "true"));
        return On(api, async c =>
        {
            Guid[] houses = await Live(api, 2);
            await api.Do<RealEstateDbContext>(db => db.Channels.ExecuteUpdateAsync(u => u.SetProperty(x => x.NextFullAt, api.Time.Now.AddHours(5))));
            async Task Settle()
            {
                for (int i = 0; i < 20 && await Next(api) <= api.Time.Now.AddSeconds(30); i++)
                {
                    await Tick(api);
                    await api.Do<ChannelUpkeep>(u => u.DailyAsync(CancellationToken.None));
                    await api.Do<ChannelMessages>(async m => await m.RunAsync(CancellationToken.None));
                    await api.Send();
                    api.Time.Now += TimeSpan.FromSeconds(10);
                }
                Assert.True(await Next(api) > api.Time.Now.AddMinutes(1), "It never rests.");
            }
            async Task DueNow(string what) => Assert.True(await Next(api) <= api.Time.Now, what);

            await Settle();
            DateTimeOffset? daily = null;
            await api.Do<RealEstateDbContext>(async db => daily = await db.Channels.MinAsync(x => x.NextFullAt));
            Assert.True(await Next(api) <= daily);

            await c.Post($"/api/v1/houses/{houses[0]}/bookings", Stay(20, 22));
            await DueNow("a booking");
            await Settle();
            foreach (string name in (string[])["booking", "reservation_request", "channel_changed", "review"])
            {
                await api.Do<RealEstateDbContext>(db => db.Channels.ExecuteUpdateAsync(u => u.SetProperty(x => x.ReviewsOn, true)));
                Assert.Equal(HttpStatusCode.NoContent, (await Announce(api, $$"""{"event":"{{name}}","property_id":"p0"}""")).StatusCode);
                await DueNow(name);
                await Settle();
            }

            // A call that failed is tried again at its time, and not looked for before.
            DateTimeOffset retry = api.Time.Now.AddMinutes(3);
            await c.Post($"/api/v1/houses/{houses[1]}/bookings", Stay(30, 32));
            await api.Do<RealEstateDbContext>(db => db.ChannelChanges.ExecuteUpdateAsync(u => u.SetProperty(x => x.RetryAt, retry)));
            Assert.Equal(retry, await Next(api));
            api.Time.Now = retry;
            await DueNow("the retry");
        });
    }

    [Fact]
    public Task A_sleeping_worker_wakes_when_an_owner_saves_or_Channex_announces()
    {
        var api = new ChannelApi();
        return On(api, async c =>
        {
            Guid house = (await Live(api, 1))[0];
            using ChannelWorker worker = ActivatorUtilities.CreateInstance<ChannelWorker>(api.Services);
            await worker.StartAsync(CancellationToken.None);
            async Task Soon(Func<bool> done, string what)
            {
                // Much less than the longest sleep.
                for (int i = 0; i < 75 && !done(); i++)
                {
                    await Task.Delay(200);
                }
                Assert.True(done(), what);
            }
            await Task.Delay(TimeSpan.FromSeconds(6));
            api.Channex.Calls.Clear();
            await c.Post($"/api/v1/houses/{house}/bookings", Stay(20, 22));
            await Soon(() => api.Channex.Calls.Contains("POST availability"), "The booking was not sent.");
            await Task.Delay(TimeSpan.FromSeconds(6));
            api.Channex.Sell(P(0), "x", D(5), D(8));
            await Announce(api, """{"event":"booking","property_id":"p0"}""");
            await Soon(() => api.Channex.Waiting == 0, "The booking was not read.");
            await worker.StopAsync(CancellationToken.None);
        });
    }

    private static async Task<DateTimeOffset?> Next(ChannelApi api)
    {
        DateTimeOffset? next = null;
        await api.Do<ChannelSchedule>(async s => next = await s.NextAsync(CancellationToken.None));
        return next;
    }

    [Theory]
    [InlineData(true, 100, 3600, 3600)]
    [InlineData(false, 300, 216_000, 86_400)]
    public void No_minute_hour_or_day_can_pass_what_Channex_allows(bool bookings, double minute, double longer, double seconds)
    {
        (double most, double perSecond) = ChannelCalls.Allowance(new ChannexOptions(), bookings);
        Assert.True(most + (perSecond * 60) <= minute + 1e-6);
        Assert.True(most + (perSecond * seconds) <= longer + 1e-6);
        Assert.True(most >= 30 && perSecond > 0.9);
    }
}
