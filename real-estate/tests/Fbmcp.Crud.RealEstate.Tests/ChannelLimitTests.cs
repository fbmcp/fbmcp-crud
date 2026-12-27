// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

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
            await api.Do<RealEstateDbContext>(db => db.ChannelProgress.ExecuteUpdateAsync(u => u.SetProperty(p => p.RequestsFullAt, api.Time.Now.AddHours(1))));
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
