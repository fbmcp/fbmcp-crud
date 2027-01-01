// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>
/// Channex, in memory, as its documentation describes it: what it refuses, what it only warns about, and that it closes
/// a night by itself when a platform sells it. It proves what we send, not that the documentation is right.
/// </summary>
internal sealed class StandInChannex(TestTime time) : HttpMessageHandler
{
    public const string Key = "stand-in-key";

    private readonly Lock _lock = new();
    private readonly List<JsonObject> _feed = [];
    private DateTimeOffset _clock = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private int _made;

    public List<string> Calls { get; } = [];
    public Dictionary<string, JsonObject> Properties { get; } = [];
    public Dictionary<string, JsonObject> RoomTypes { get; } = [];
    public Dictionary<string, JsonObject> RatePlans { get; } = [];
    public Dictionary<(string Property, DateOnly Night), int> Free { get; } = [];
    public Dictionary<(string Property, DateOnly Night), (string? Rate, int MinStay, bool Stop)> Rates { get; } = [];

    /// <summary>Answers a call instead of doing it, when it returns something.</summary>
    public Func<string, HttpResponseMessage?>? Fail { get; set; }

    /// <summary>Runs while a call is on its way.</summary>
    public Func<string, Task>? During { get; set; }

    public int Waiting => _feed.Count;

    public Dictionary<string, JsonObject> Groups { get; } = [];
    public HashSet<(string Group, string Property)> Members { get; } = [];
    public Dictionary<string, JsonObject> Accounts { get; } = [];
    public Dictionary<string, JsonObject> Events { get; } = [];

    public Dictionary<string, JsonObject> Reviews { get; } = [];

    /// <summary>The properties whose reviews are switched on.</summary>
    public HashSet<string> ReviewsOn { get; } = [];

    /// <summary>Every reply that arrived.</summary>
    public List<(string Review, string Text)> Replies { get; } = [];

    /// <summary>A guest writes a review at a platform.</summary>
    public string Review(string property, string? text, DateTimeOffset at, string ota = "AirBNB", double? score = 8, Action<JsonObject>? change = null, string? booking = null)
    {
        string id = $"review-{++_made}";
        var a = new JsonObject
        {
            ["content"] = text,
            ["guest_name"] = "Grace",
            ["overall_score"] = score,
            ["scores"] = new JsonArray(new JsonObject { ["category"] = "clean", ["score"] = 6 }),
            ["tags"] = new JsonArray("guest_review_host_positive_responsive_host"),
            ["ota"] = ota,
            ["is_hidden"] = false,
            ["is_replied"] = false,
            ["reply"] = null,
            ["received_at"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
        };
        change?.Invoke(a);
        var of = new JsonObject { ["property"] = new JsonObject { ["data"] = new JsonObject { ["id"] = property, ["type"] = "property" } } };
        if (booking is not null)
        {
            of["booking"] = new JsonObject { ["data"] = new JsonObject { ["id"] = booking, ["type"] = "booking" } };
        }
        Reviews[id] = new JsonObject { ["type"] = "review", ["id"] = id, ["attributes"] = a, ["relationships"] = of };
        return id;
    }

    public Dictionary<string, JsonObject> Threads { get; } = [];

    /// <summary>What was said, by conversation, in the order it was said.</summary>
    public Dictionary<string, List<JsonObject>> Said { get; } = [];

    /// <summary>A conversation with a guest at a platform.</summary>
    public string Talk(string property, string guest, string? booking = null, string platform = "Airbnb")
    {
        string id = $"thread-{++_made}";
        var of = new JsonObject { ["property"] = new JsonObject { ["data"] = new JsonObject { ["id"] = property } } };
        Threads[id] = new JsonObject
        {
            ["type"] = "message_thread",
            ["id"] = id,
            ["attributes"] = new JsonObject { ["title"] = guest, ["provider"] = platform, ["is_closed"] = false, ["message_count"] = 0, ["last_message"] = null },
            ["relationships"] = of,
        };
        Said[id] = [];
        if (booking is not null)
        {
            Assign(id, booking);
        }
        return id;
    }

    public void Assign(string thread, string booking) =>
        Threads[thread]["relationships"]!["booking"] = new JsonObject { ["data"] = new JsonObject { ["id"] = booking } };

    public string Say(string thread, string sender, string? text, DateTimeOffset at, JsonNode? meta = null, params string[] files)
    {
        string id = $"message-{++_made}";
        string when = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
        Said[thread].Add(new JsonObject
        {
            ["type"] = "message",
            ["id"] = id,
            ["attributes"] = new JsonObject
            {
                ["message"] = text,
                ["sender"] = sender,
                ["attachments"] = new JsonArray([.. files.Select(f => JsonValue.Create(f))]),
                ["inserted_at"] = when,
                ["meta"] = meta,
            },
        });
        JsonNode a = Threads[thread]["attributes"]!;
        a["message_count"] = Said[thread].Count;
        a["last_message"] = new JsonObject { ["message"] = text, ["sender"] = sender, ["inserted_at"] = when };
        return id;
    }

    private HttpResponseMessage Thread(HttpRequestMessage request, string path, JsonNode body)
    {
        string[] parts = path.Split('/');
        if (parts.Length == 1)
        {
            string property = Query(request.RequestUri!)["filter[property_id]"];
            return ReviewsOn.Contains(property)
                ? Page(request.RequestUri!, Threads.Values.Where(t => Property(t) == property))
                : Answer(HttpStatusCode.Forbidden);
        }
        if (!Threads.TryGetValue(parts[1], out JsonObject? thread))
        {
            return Answer(HttpStatusCode.NotFound);
        }
        if (parts.Length == 2)
        {
            return Answer(HttpStatusCode.OK, new JsonObject { ["data"] = thread.DeepClone() }.ToJsonString());
        }
        if (request.Method == HttpMethod.Get)
        {
            return Page(request.RequestUri!, Said[parts[1]].AsEnumerable().Reverse());
        }
        string id = Say(parts[1], "property", body["message"]!["message"]!.GetValue<string>(), time.Now);
        return Answer(HttpStatusCode.OK, new JsonObject { ["data"] = new JsonObject { ["id"] = id, ["type"] = "message" } }.ToJsonString());
    }

    private static HttpResponseMessage Photo()
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        r.Content.Headers.ContentType = new("image/png");
        return r;
    }

    /// <summary>What was sent to answer each request.</summary>
    public Dictionary<string, string> Answers { get; } = [];

    /// <summary>The owner links an account on Channex's own page.</summary>
    public string Link(string platform, bool active, string? amount, params string[] properties)
    {
        string id = $"acc-{++_made}";
        Accounts[id] = new JsonObject
        {
            ["type"] = "channel",
            ["id"] = id,
            ["attributes"] = new JsonObject
            {
                ["channel"] = platform,
                ["is_active"] = active,
                ["settings"] = amount is null ? [] : new JsonObject { ["booking_amount_settings"] = amount },
                ["properties"] = new JsonArray([.. properties.Select(p => JsonValue.Create(p))]),
                ["actions"] = new JsonArray("load_future_reservations"),
            },
        };
        return id;
    }

    /// <summary>A guest asks for something at Airbnb.</summary>
    public string Ask(string property, string kind, JsonObject payload, DateTimeOffset at)
    {
        string id = $"ask-{++_made}";
        payload["resolved"] = false;
        Events[id] = new JsonObject
        {
            ["type"] = "live_feed_event",
            ["id"] = id,
            ["attributes"] = new JsonObject
            {
                ["event"] = kind,
                ["property_id"] = property,
                ["payload"] = payload,
                ["inserted_at"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
            },
        };
        return id;
    }

    public static HttpResponseMessage Answer(HttpStatusCode status, string body = "{}", int? retryAfter = null)
    {
        var r = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (retryAfter is { } s)
        {
            r.Headers.RetryAfter = new(TimeSpan.FromSeconds(s));
        }
        return r;
    }

    /// <summary>A platform sells, changes or cancels a stay.</summary>
    public string Sell(string property, string booking, DateOnly from, DateOnly to, string status = "new", string ota = "Booking.com",
        string amount = "300.00", string commission = "45.00", string currency = "EUR", Action<JsonObject>? change = null, bool late = false)
    {
        lock (_lock)
        {
            string id = $"rev-{++_made}";
            DateTimeOffset at = late ? new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero) : _clock = _clock.AddSeconds(1);
            var a = new JsonObject
            {
                ["id"] = id,
                ["property_id"] = property,
                ["booking_id"] = booking,
                ["unique_id"] = "X-" + booking,
                ["ota_reservation_code"] = "R" + booking,
                ["ota_name"] = ota,
                ["status"] = status,
                ["arrival_date"] = Day(from),
                ["departure_date"] = Day(to),
                ["amount"] = amount,
                ["ota_commission"] = commission,
                ["currency"] = currency,
                ["notes"] = "Late arrival",
                ["customer"] = new JsonObject { ["name"] = "Grace", ["surname"] = "Hopper", ["mail"] = "guest@platform.test", ["phone"] = "+30 1" },
                ["occupancy"] = new JsonObject { ["adults"] = 2, ["children"] = 1, ["infants"] = 0 },
                ["inserted_at"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
            };
            change?.Invoke(a);
            _feed.Add(new JsonObject { ["type"] = "booking_revision", ["id"] = id, ["attributes"] = a });
            if (status == "new")
            {
                for (DateOnly d = from; d < to; d = d.AddDays(1))
                {
                    Free[(property, d)] = 0;
                }
            }
            return id;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", "", StringComparison.Ordinal);
        string call = $"{request.Method} {path}";
        string body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        if (During is { } during)
        {
            await during(call);
        }
        lock (_lock)
        {
            Calls.Add(call);
            if (!request.Headers.TryGetValues("user-api-key", out IEnumerable<string>? key) || key.Single() != Key)
            {
                return Answer(HttpStatusCode.Unauthorized, """{"errors":{"code":"unauthorized","title":"Unauthorized"}}""");
            }
            if (Fail?.Invoke(call) is { } failed)
            {
                return failed;
            }
            JsonNode json = JsonNode.Parse(body)!;
            return call switch
            {
                "POST properties" => Make(Properties, json["property"]!, "title", "currency"),
                "POST room_types" => Make(RoomTypes, json["room_type"]!, "title", "property_id", "count_of_rooms", "occ_adults"),
                "POST rate_plans" => Make(RatePlans, json["rate_plan"]!, "title", "property_id", "room_type_id", "options"),
                "POST availability" => Values(json, v => Free[(Of(v), v.Night)] = v.Value["availability"]!.GetValue<int>(), RoomTypes, "room_type_id"),
                "POST restrictions" => Values(json, v => Rates[(Of(v), v.Night)] =
                    (v.Value["rate"]?.GetValue<string>(), v.Value["min_stay_arrival"]!.GetValue<int>(), v.Value["stop_sell"]!.GetValue<bool>()), RatePlans, "rate_plan_id"),
                "GET booking_revisions/feed" => Feed(request.RequestUri),
                "POST groups" => Make(Groups, json["group"]!, "title"),
                "POST auth/one_time_token" => Token(json["one_time_token"]!),
                "GET channels" => Page(request.RequestUri, Accounts.Values.Where(a => Query(request.RequestUri).GetValueOrDefault("filter[property_id]") is not { } p
                    || a["attributes"]!["properties"]!.AsArray().Any(x => x!.GetValue<string>() == p))),
                "GET live_feed" => Page(request.RequestUri, Events.Values.Where(e => e["attributes"]!["event"]!.GetValue<string>() == Query(request.RequestUri)["filter[event]"])
                    .OrderByDescending(e => e["attributes"]!["inserted_at"]!.GetValue<string>(), StringComparer.Ordinal)),
                "GET reviews" => ReviewsOn.Count == 0 ? Answer(HttpStatusCode.Forbidden)
                    : Page(request.RequestUri, Reviews.Values
                        .Where(r => ReviewsOn.Contains(Property(r)) && Query(request.RequestUri).GetValueOrDefault("filter[property_id]", Property(r)) == Property(r))
                        .OrderByDescending(r => r["attributes"]!["received_at"]!.GetValue<string>(), StringComparer.Ordinal)),
                "POST applications/install" => ReviewsOn.Add(json["application_installation"]!["property_id"]!.GetValue<string>())
                    ? Answer(HttpStatusCode.OK) : Answer(HttpStatusCode.UnprocessableEntity),
                _ when path.StartsWith("message_threads", StringComparison.Ordinal) => Thread(request, path, json),
                "GET attachments/photo-1" => Photo(),
                _ when call.StartsWith("GET properties/", StringComparison.Ordinal) => Answer(Properties.ContainsKey(path.Split('/')[1]) ? HttpStatusCode.OK : HttpStatusCode.NotFound),
                _ when call.EndsWith("/deactivate", StringComparison.Ordinal) => Deactivate(path.Split('/')[1]),
                _ when request.Method == HttpMethod.Delete => Remove(path.Split('/')[0], path.Split('/')[1], request.RequestUri.Query == "?force=true"),
                _ when call.StartsWith("POST reviews/", StringComparison.Ordinal) => Reply(path.Split('/')[1], json["reply"]!["reply"]!.GetValue<string>()),
                _ when call.StartsWith("POST groups/", StringComparison.Ordinal) => Members.Add((path.Split('/')[1], path.Split('/')[3]))
                    ? Answer(HttpStatusCode.OK) : Answer(HttpStatusCode.UnprocessableEntity),
                _ when call.EndsWith("/execute/load_future_reservations", StringComparison.Ordinal) => Answer(HttpStatusCode.OK),
                _ when call.EndsWith("/resolve", StringComparison.Ordinal) => Resolve(path.Split('/')[1], json["resolution"]!),
                _ when call.StartsWith("PUT properties/", StringComparison.Ordinal) => Update(path.Split('/')[1], json["property"]!),
                _ when call.EndsWith("/ack", StringComparison.Ordinal) => Acknowledge(path.Split('/')[1]),
                _ => Answer(HttpStatusCode.NotFound),
            };
        }
    }

    private HttpResponseMessage Deactivate(string account)
    {
        if (!Accounts.TryGetValue(account, out JsonObject? a))
        {
            return Answer(HttpStatusCode.NotFound);
        }
        a["attributes"]!["is_active"] = false;
        return Answer(HttpStatusCode.OK);
    }

    /// <summary>An active account is refused, and so is a property with accounts unless it is forced, and a group with properties.</summary>
    private HttpResponseMessage Remove(string what, string id, bool force)
    {
        bool Sells(JsonObject a) => a["attributes"]!["properties"]!.AsArray().Any(p => p!.GetValue<string>() == id);
        bool known = what switch { "channels" => Accounts.ContainsKey(id), "properties" => Properties.ContainsKey(id), "groups" => Groups.ContainsKey(id), _ => false };
        if (!known)
        {
            return Answer(HttpStatusCode.NotFound);
        }
        switch (what)
        {
            case "channels" when Accounts[id]["attributes"]!["is_active"]!.GetValue<bool>():
                return Answer(HttpStatusCode.UnprocessableEntity);
            case "channels":
                Accounts.Remove(id);
                break;
            case "properties" when !force && Accounts.Values.Any(Sells):
                return Answer(HttpStatusCode.UnprocessableEntity);
            case "properties":
                Properties.Remove(id);
                Members.RemoveWhere(m => m.Property == id);
                break;
            case "groups" when Members.Any(m => m.Group == id):
                return Answer(HttpStatusCode.BadRequest);
            default:
                Groups.Remove(id);
                break;
        }
        return Answer(HttpStatusCode.OK, """{"meta":{"message":"Success"}}""");
    }

    private static string Property(JsonObject review) => review["relationships"]!["property"]!["data"]!["id"]!.GetValue<string>();

    private HttpResponseMessage Reply(string review, string text)
    {
        Replies.Add((review, text));
        return Answer(HttpStatusCode.OK);
    }

    private static string Of((JsonObject Value, DateOnly Night) v) => v.Value["property_id"]!.GetValue<string>();

    private HttpResponseMessage Make(Dictionary<string, JsonObject> into, JsonNode body, params string[] required)
    {
        string[] missing = [.. required.Where(f => body[f] is null)];
        if (missing.Length > 0)
        {
            var why = new JsonObject { ["errors"] = new JsonObject { ["details"] = new JsonObject { [missing[0]] = new JsonArray("can't be blank") } } };
            return Answer(HttpStatusCode.UnprocessableEntity, why.ToJsonString());
        }
        string id = $"id-{++_made}";
        into[id] = body.DeepClone().AsObject();
        return Answer(HttpStatusCode.Created, new JsonObject { ["data"] = new JsonObject { ["id"] = id } }.ToJsonString());
    }

    private HttpResponseMessage Token(JsonNode body) =>
        Members.Contains((body["group_id"]!.GetValue<string>(), body["property_id"]!.GetValue<string>()))
            ? Answer(HttpStatusCode.OK, """{"data":{"token":"one-time"}}""")
            : Answer(HttpStatusCode.UnprocessableEntity);

    private static Dictionary<string, string> Query(Uri uri) =>
        Uri.UnescapeDataString(uri.Query).TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);

    /// <summary>At most 100 of a list at a time.</summary>
    private static HttpResponseMessage Page(Uri uri, IEnumerable<JsonObject> items)
    {
        Dictionary<string, string> q = Query(uri);
        int limit = int.Parse(q["pagination[limit]"], CultureInfo.InvariantCulture), page = int.Parse(q["pagination[page]"], CultureInfo.InvariantCulture);
        Assert.InRange(limit, 1, 100);
        return Answer(HttpStatusCode.OK, new JsonObject { ["data"] = new JsonArray([.. items.Skip((page - 1) * limit).Take(limit).Select(i => i.DeepClone())]) }.ToJsonString());
    }

    private HttpResponseMessage Resolve(string id, JsonNode resolution)
    {
        JsonObject payload = Events[id]["attributes"]!["payload"]!.AsObject();
        if (!payload["resolved"]!.GetValue<bool>())
        {
            Answers[id] = resolution.ToJsonString();
            payload["resolved"] = true;
            payload["resolution"] = resolution["accept"]?.ToString() switch { "true" or "accept" => "accepted", "false" or "decline" => "declined", _ => "preapproval" };
        }
        return Answer(HttpStatusCode.OK, new JsonObject { ["data"] = Events[id].DeepClone() }.ToJsonString());
    }

    private HttpResponseMessage Update(string id, JsonNode body)
    {
        Properties[id] = body.DeepClone().AsObject();
        return Answer(HttpStatusCode.OK);
    }

    private HttpResponseMessage Values(JsonNode json, Action<(JsonObject Value, DateOnly Night)> apply, Dictionary<string, JsonObject> known, string idField)
    {
        var warnings = new JsonArray();
        foreach (JsonObject v in json["values"]!.AsArray().Select(n => n!.AsObject()))
        {
            DateOnly from = DateOnly.ParseExact(v["date_from"]!.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            DateOnly to = DateOnly.ParseExact(v["date_to"]!.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            DateOnly today = DateOnly.FromDateTime(time.Now.UtcDateTime);
            bool ok = known.ContainsKey(v[idField]!.GetValue<string>()) && from >= today.AddDays(-1) && to >= from && to < today.AddDays(501)
                      && v.All(f => f.Value is not null)
                      && (v["rate"] is null || decimal.Parse(v["rate"]!.GetValue<string>(), CultureInfo.InvariantCulture) > 0m);
            if (!ok)
            {
                warnings.Add(new JsonObject { ["warning"] = new JsonObject { ["value"] = new JsonArray("is invalid") } });
                continue;
            }
            for (DateOnly d = from; d <= to; d = d.AddDays(1))
            {
                apply((v, d));
            }
        }
        var answer = new JsonObject
        {
            ["data"] = new JsonArray(new JsonObject { ["id"] = $"task-{++_made}", ["type"] = "task" }),
            ["meta"] = new JsonObject { ["message"] = "Success", ["warnings"] = warnings },
        };
        return Answer(HttpStatusCode.OK, answer.ToJsonString());
    }

    private HttpResponseMessage Feed(Uri uri)
    {
        Dictionary<string, string> q = Query(uri);
        Assert.Equal("asc", q["order[inserted_at]"]);
        string? property = q.GetValueOrDefault("filter[property_id]");
        return Page(uri, _feed.Where(r => property is null || r["attributes"]!["property_id"]!.GetValue<string>() == property)
            .OrderBy(r => r["attributes"]!["inserted_at"]!.GetValue<string>(), StringComparer.Ordinal));
    }

    private HttpResponseMessage Acknowledge(string id) =>
        _feed.RemoveAll(r => r["id"]!.GetValue<string>() == id) > 0
            ? Answer(HttpStatusCode.OK, """{"meta":{"message":"Success"}}""")
            : Answer(HttpStatusCode.NotFound);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
