// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Api.Channels;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Abstractions;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>
/// Channex with its limits, its speed and only what a big test needs. It counts each limit over the last 60 seconds,
/// the strictest way there is.
/// </summary>
internal sealed class BusyChannex : HttpMessageHandler
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Queue<DateTime>> _calls = [];
    private readonly List<(string Id, string Property, string Json)> _feed = [];

    public int Refused { get; private set; }
    public int Calls { get; private set; }
    public int Pushes { get; private set; }

    /// <summary>Calls about reviews. Each answer is a full page, so there is always more to read.</summary>
    public int Reviews { get; private set; }

    /// <summary>Calls about guests' conversations.</summary>
    public int Messages { get; private set; }

    /// <summary>When each sold night was first closed from here.</summary>
    public ConcurrentDictionary<string, DateTime> Closed { get; } = new();
    public ConcurrentDictionary<string, DateOnly> Sold { get; } = new();

    /// <summary>A sold night that was open again, and never closed since.</summary>
    public ConcurrentDictionary<string, bool> Open { get; } = new();

    public void Sell(string property, DateOnly night)
    {
        string id = Guid.NewGuid().ToString("N");
        var a = new JsonObject
        {
            ["id"] = id,
            ["property_id"] = property,
            ["booking_id"] = "b" + id,
            ["ota_name"] = "Airbnb",
            ["status"] = "new",
            ["arrival_date"] = Day(night),
            ["departure_date"] = Day(night.AddDays(1)),
            ["amount"] = "100",
            ["ota_commission"] = "0",
            ["currency"] = "EUR",
            ["inserted_at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
        };
        lock (_lock)
        {
            Sold[property] = night;
            _feed.Add((id, property, new JsonObject { ["id"] = id, ["attributes"] = a }.ToJsonString()));
        }
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private bool Allowed(string name, int perMinute)
    {
        if (!_calls.TryGetValue(name, out Queue<DateTime>? calls))
        {
            _calls[name] = calls = new Queue<DateTime>();
        }
        while (calls.TryPeek(out DateTime first) && DateTime.UtcNow - first >= TimeSpan.FromMinutes(1))
        {
            calls.Dequeue();
        }
        calls.Enqueue(DateTime.UtcNow);
        return calls.Count <= perMinute;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", "", StringComparison.Ordinal);
        string query = Uri.UnescapeDataString(request.RequestUri.Query);
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        await Task.Delay(150, cancellationToken);
        lock (_lock)
        {
            Calls++;
            bool bookings = path.StartsWith("booking_revisions", StringComparison.Ordinal) || path.StartsWith("live_feed", StringComparison.Ordinal);
            bool messages = path.StartsWith("message_threads", StringComparison.Ordinal);
            if (!Allowed(bookings ? "bookings" : messages ? "messages" : "other", bookings || messages ? 100 : 300))
            {
                Refused++;
                return StandInChannex.Answer(HttpStatusCode.TooManyRequests, retryAfter: 60);
            }
            if (path is "reviews" or "applications/install")
            {
                Reviews++;
                int at = query.IndexOf("filter[property_id]=", StringComparison.Ordinal);
                string property = at < 0 ? "p1" : query[(at + 20)..].Split('&')[0];
                int page = path == "reviews" ? int.Parse(query.Split("pagination[page]=")[1].Split('&')[0], CultureInfo.InvariantCulture) : 9;
                return Json(page > 2 ? "[]" : "[" + string.Join(',', Enumerable.Range(0, 100).Select(i => new JsonObject
                {
                    ["id"] = $"{property}-{page}-{i}",
                    ["attributes"] = new JsonObject { ["content"] = "Nice.", ["ota"] = "AirBNB", ["overall_score"] = 9, ["received_at"] = DateTime.UtcNow.AddDays(-page).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) },
                    ["relationships"] = new JsonObject { ["property"] = new JsonObject { ["data"] = new JsonObject { ["id"] = property } } },
                }.ToJsonString())) + "]");
            }
            if (messages)
            {
                Messages++;
                string property = query.Split("filter[property_id]=")[1].Split('&')[0];
                int page = int.Parse(query.Split("pagination[page]=")[1].Split('&')[0], CultureInfo.InvariantCulture);
                return Json(page > 2 ? "[]" : "[" + string.Join(',', Enumerable.Range(0, 100).Select(i => new JsonObject
                {
                    ["id"] = $"t-{property}-{page}-{i}",
                    ["attributes"] = new JsonObject { ["message_count"] = 1 },
                    ["relationships"] = new JsonObject { ["property"] = new JsonObject { ["data"] = new JsonObject { ["id"] = property } } },
                }.ToJsonString())) + "]");
            }
            if (path == "booking_revisions/feed")
            {
                int at = query.IndexOf("filter[property_id]=", StringComparison.Ordinal);
                string? property = at < 0 ? null : query[(at + 20)..];
                int page = int.Parse(query.Split("pagination[page]=")[1].Split('&')[0], CultureInfo.InvariantCulture);
                return Json("[" + string.Join(',', _feed.Where(f => property is null || f.Property == property).Skip((page - 1) * 100).Take(100).Select(f => f.Json)) + "]");
            }
            if (path.EndsWith("/ack", StringComparison.Ordinal))
            {
                string id = path.Split('/')[1];
                _feed.RemoveAll(f => f.Id == id);
                return Json("[]");
            }
            if (path is "availability" or "restrictions")
            {
                Pushes++;
                foreach (string house in JsonDocument.Parse(body).RootElement.GetProperty("values").EnumerateArray()
                    .Select(v => v.GetProperty("property_id").GetString()!).Distinct())
                {
                    if (!Allowed($"{path} {house}", 10))
                    {
                        Refused++;
                        return StandInChannex.Answer(HttpStatusCode.TooManyRequests, retryAfter: 60);
                    }
                }
                foreach (JsonElement v in JsonDocument.Parse(body).RootElement.GetProperty("values").EnumerateArray())
                {
                    string property = v.GetProperty("property_id").GetString()!;
                    if (path == "restrictions" || !Sold.TryGetValue(property, out DateOnly night))
                    {
                        continue;
                    }
                    if (string.CompareOrdinal(v.GetProperty("date_from").GetString(), Day(night)) <= 0 && string.CompareOrdinal(v.GetProperty("date_to").GetString(), Day(night)) >= 0)
                    {
                        bool open = v.GetProperty("availability").GetInt32() > 0;
                        Open[property] = open;
                        if (!open)
                        {
                            Closed.TryAdd(property, DateTime.UtcNow);
                        }
                    }
                }
                return Json("[]");
            }
            return Json("[]");
        }
    }

    private static HttpResponseMessage Json(string data) => new(HttpStatusCode.OK) { Content = new StringContent($"{{\"data\":{data}}}", Encoding.UTF8, "application/json") };
}

/// <summary>Takes about two minutes, so it runs only with FBMCP_CRUD_LOAD=1.</summary>
public sealed class ChannelLoadTests(ITestOutputHelper output)
{
    private const int Houses = 30_000;

    private sealed class LoadApi(BusyChannex channex) : ApiFactory
    {
        protected override void Configure(IWebHostBuilder builder)
        {
            builder.UseSetting("Channex:ApiKey", "stand-in-key");
            builder.UseSetting("Channex:WebhookSecret", ChannelApi.Secret);
            // Reviews and messages are both on, as they are by default.
            builder.UseSetting("Logging:LogLevel:Default", "Warning");
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<TimeProvider>();
                s.AddSingleton(TimeProvider.System);
                s.AddHttpClient<ChannexClient>().ConfigurePrimaryHttpMessageHandler(() => channex).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            });
        }
    }

    [Fact]
    public async Task With_30000_houses_a_sold_night_is_closed_within_a_minute_also_during_the_daily_repeat_and_while_reviews_are_switched_on()
    {
        if (Environment.GetEnvironmentVariable("FBMCP_CRUD_LOAD") != "1")
        {
            return;
        }
        using var channex = new BusyChannex();
        var api = new LoadApi(channex);
        await api.InitializeAsync();
        try
        {
            await api.Db(async db =>
            {
                db.Database.SetCommandTimeout(120);
                await db.Database.ExecuteSqlAsync(
                    $"""
                     INSERT INTO houses (id, owner_id, name, address, postcode, currency, type, size_unit, tenure, rental_mode, nightly_rate, time_zone, bedrooms, archived, created_at, updated_at)
                     SELECT ('00000000-0000-0000-0000-' || lpad(i::text, 12, '0'))::uuid, 'user-owner-' || (i % 10000), 'House ' || i, '', '', 'EUR', 'Flat', 'SquareMetres', 'Freehold', 'ShortLet', 100, 'Europe/Athens', 1, false, now(), now()
                     FROM generate_series(1, {Houses}) i
                     """);
                // A sixth of all houses is due for the daily repeat at once: far more than the calls of this test.
                await db.Database.ExecuteSqlAsync(
                    $"""
                     INSERT INTO channel_links (house_id, state, property_id, room_type_id, rate_plan_id, details_changed, live_at, nights_held, grouped, attempts, night_calls, price_calls, next_full_at, created_at)
                     SELECT id, 'Open', 'p' || right(id::text, 12)::int, 'r', 't', false, now(), false, true, 0, ARRAY[]::timestamptz[], ARRAY[]::timestamptz[], now() + (CASE WHEN random() < 0.17 THEN interval '0' ELSE random() * interval '24 hours' END), now()
                     FROM houses
                     """);
                // All of them have an account, and none has its reviews yet: the hour in which reviews are switched on.
                await db.Database.ExecuteSqlAsync(
                    $"""
                     INSERT INTO channel_accounts (house_id, external_id, platform, active, wrong_amount, imported_at)
                     SELECT id, 'a' || right(id::text, 12)::int, 'Airbnb', true, false, now() FROM houses
                     """);
                await db.Database.ExecuteSqlAsync($"ANALYZE");
            });
            HttpClient hook = api.CreateClient();
            hook.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Proxy);
            hook.DefaultRequestHeaders.Add(ChannelEndpoints.SecretHeader, ChannelApi.Secret);
            await Task.Delay(TimeSpan.FromSeconds(12));

            // 80 bookings in 60 seconds, a quarter of them entered by hand: at 10,000 users that is about twenty times a usual day.
            DateOnly night = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(40);
            var told = new Dictionary<string, DateTime>();
            for (int i = 0; i < 80; i++)
            {
                string property = "p" + (1 + (i * 371 % Houses));
                if (i % 4 == 3)
                {
                    // Entered here by the owner; nobody announces it.
                    channex.Sold[property] = night;
                    told[property] = DateTime.UtcNow;
                    int house = int.Parse(property[1..], CultureInfo.InvariantCulture);
                    (await api.As($"owner-{house % 10000}").Post($"/api/v1/houses/00000000-0000-0000-0000-{house:D12}/bookings",
                        new BookingInput("Ada", night, night.AddDays(1), 1, BookingChannel.Direct, 100m, 0m, BookingStatus.Confirmed, null))).EnsureSuccessStatusCode();
                    await Task.Delay(750);
                    continue;
                }
                channex.Sell(property, night);
                told[property] = DateTime.UtcNow;
                (await hook.PostAsync("/api/v1/channel-events", new StringContent($$"""{"event":"booking","property_id":"{{property}}"}"""))).EnsureSuccessStatusCode();
                await Task.Delay(750);
            }
            for (int i = 0; i < 60 && channex.Closed.Count < told.Count; i++)
            {
                await Task.Delay(1000);
            }
            await Task.Delay(TimeSpan.FromSeconds(5));
            double[] seconds = [.. told.Select(t => channex.Closed.TryGetValue(t.Key, out DateTime at) ? (at - t.Value).TotalSeconds : 999).Order()];
            output.WriteLine($"Closed after: middle {seconds[40]:0.0} s, slowest {seconds[^1]:0.0} s. Calls {channex.Calls}, of which nights and prices {channex.Pushes} reviews {channex.Reviews} and messages {channex.Messages}. Refused by Channex: {channex.Refused}.");
            Assert.True(seconds[^1] <= 60, $"The slowest took {seconds[^1]:0.0} s.");
            Assert.Equal(0, channex.Refused);
            Assert.DoesNotContain(true, channex.Open.Values);
            // The sold nights come first, and the repeat shares what is left with the reviews: about 50 calls each here.
            Assert.True(channex.Pushes > told.Count + 25, "The daily repeat did not run meanwhile.");
            Assert.True(channex.Reviews > 30, "No reviews were read meanwhile.");
            Assert.True(channex.Messages > 30, "No conversations were looked through meanwhile.");
        }
        finally
        {
            await ((IAsyncLifetime)api).DisposeAsync();
        }
    }
}
