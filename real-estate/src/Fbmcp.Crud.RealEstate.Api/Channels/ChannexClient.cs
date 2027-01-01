// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fbmcp.Crud.RealEstate.Api.Channels;

/// <summary>The <c>Channex</c> settings. Without a key nothing is connected and nothing is called.</summary>
public sealed record ChannexOptions
{
    public const int MinSecretLength = 32;

    public Uri BaseUrl { get; init; } = new("https://staging.channex.io/api/v1/");

    /// <summary>Secret.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Secret. The value Channex sends in <c>X-Channex-Webhook-Secret</c>. Without it nothing is
    /// announced: news comes only at the start, when an owner asks for it, before nights open, and once a day.</summary>
    public string? WebhookSecret { get; init; }

    /// <summary>What Channex allows one key: calls about bookings and guests' requests, as many again about messages, and all other calls.</summary>
    public int BookingCallsPerMinute { get; init; } = 100;

    public int BookingCallsPerHour { get; init; } = 3600;
    public int CallsPerMinute { get; init; } = 300;
    public int CallsPerDay { get; init; } = 216_000;

    /// <summary>Reads guests' reviews. It switches them on at Channex for every linked house, which may cost money there.</summary>
    public bool Reviews { get; init; } = true;

    /// <summary>Passes guests' messages on to fbmcp-messages. It uses the same app at Channex as the reviews, so it may cost money too.</summary>
    public bool Messages { get; init; } = true;

    public bool Enabled => !string.IsNullOrWhiteSpace(ApiKey);

    public static ChannexOptions Read(IConfiguration config)
    {
        IConfigurationSection s = config.GetSection("Channex");
        string? url = s["BaseUrl"];
        var o = new ChannexOptions
        {
            ApiKey = s["ApiKey"]?.Trim(),
            WebhookSecret = s["WebhookSecret"]?.Trim(),
            Reviews = s.GetValue("Reviews", true),
            Messages = s.GetValue("Messages", true),
        };
        o = o with
        {
            BookingCallsPerMinute = Limit(s, nameof(BookingCallsPerMinute), o.BookingCallsPerMinute),
            BookingCallsPerHour = Limit(s, nameof(BookingCallsPerHour), o.BookingCallsPerHour),
            CallsPerMinute = Limit(s, nameof(CallsPerMinute), o.CallsPerMinute),
            CallsPerDay = Limit(s, nameof(CallsPerDay), o.CallsPerDay),
        };
        if (!string.IsNullOrWhiteSpace(url))
        {
            // Every call carries the key, so it never travels unencrypted.
            if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out Uri? u) || u.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException("Channex:BaseUrl must be an https address.");
            }
            o = o with { BaseUrl = u };
        }
        if (!string.IsNullOrEmpty(o.WebhookSecret) && o.WebhookSecret.Length < MinSecretLength)
        {
            throw new InvalidOperationException($"Channex:WebhookSecret must have at least {MinSecretLength} characters.");
        }
        return o;
    }

    private static int Limit(IConfigurationSection s, string name, int usual)
    {
        int n = s.GetValue(name, usual);
        // Less than this and the calls that may wait would never go out.
        return n >= 3 ? n : throw new InvalidOperationException($"Channex:{name} must be at least 3.");
    }
}

/// <summary>A call Channex did not carry out.</summary>
/// <param name="down">Nothing else would work now either: no answer, an error of theirs, or a refused key.</param>
/// <param name="retryAfter">How long Channex asked to wait.</param>
/// <param name="notSent">It never went out: the calls Channex allows are used up for now. That is no failure.</param>
/// <param name="oneHouse">Channex asked to slow down for one property only.</param>
public sealed class ChannexException(
    string message, bool down = false, TimeSpan? retryAfter = null, HttpStatusCode? status = null, Exception? inner = null, bool notSent = false, bool oneHouse = false)
    : Exception(message, inner)
{
    public bool Down { get; } = down;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public HttpStatusCode? Status { get; } = status;
    public bool NotSent { get; } = notSent;
    public bool OneHouse { get; } = oneHouse;
}

/// <summary>
/// The calls to Channex's API that the sync needs. It decides nothing and never tries again by itself. Every call is
/// counted first, so none can pass the limits.
/// </summary>
internal sealed class ChannexClient(HttpClient http, ChannelCalls calls)
{
    public const int FeedPage = 100;

    /// <summary>What an answer that is no JSON object reads as.</summary>
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    /// <summary>Makes a property, room type or rate plan. Returns its id.</summary>
    public async Task<string> CreateAsync(string collection, string name, JsonObject body, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, collection, new JsonObject { [name] = body }, CallKind.Other, ct);
        return answer.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
               && data.TryGetProperty("id", out JsonElement id) && id.GetString() is { Length: > 0 } made
            ? made
            : throw new ChannexException($"Channex gave no id for the new {name.Replace('_', ' ')}.");
    }

    public Task UpdatePropertyAsync(string id, JsonObject body, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"properties/{Uri.EscapeDataString(id)}", new JsonObject { ["property"] = body }, CallKind.Other, ct);

    /// <summary>Sends free nights (<c>availability</c>) or prices (<c>restrictions</c>). Returns Channex's task ids.</summary>
    /// <param name="routine">Nothing changed, so it may wait for the calls that matter more.</param>
    public async Task<IReadOnlyList<string>> PushAsync(string endpoint, JsonArray values, bool routine, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, endpoint, new JsonObject { ["values"] = values }, routine ? CallKind.OtherLater : CallKind.Other, ct);
        // Channex answers 200 to values it does not accept, and lists them as warnings.
        if (answer.TryGetProperty("meta", out JsonElement meta) && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("warnings", out JsonElement w) && w.ValueKind == JsonValueKind.Array && w.GetArrayLength() > 0)
        {
            string why = w[0].ValueKind == JsonValueKind.Object && w[0].TryGetProperty("warning", out JsonElement first) ? first.GetRawText() : w[0].GetRawText();
            throw new ChannexException($"Channex did not accept {w.GetArrayLength()} of the values: {why}");
        }
        return answer.TryGetProperty("data", out JsonElement tasks) && tasks.ValueKind == JsonValueKind.Array
            ? [.. tasks.EnumerateArray().Select(t => t.TryGetProperty("id", out JsonElement id) ? id.ToString() : "")]
            : [];
    }

    /// <summary>A page of the booking versions that were not acknowledged yet, oldest first. It waits for its turn.</summary>
    /// <param name="property">Only of this one; null: of all.</param>
    public async Task<IReadOnlyList<JsonElement>> FeedAsync(string? property, int page, CancellationToken ct)
    {
        string url = string.Create(CultureInfo.InvariantCulture,
            $"booking_revisions/feed?order[inserted_at]=asc&pagination[limit]={FeedPage}&pagination[page]={page}{(property is null ? "" : $"&filter[property_id]={Uri.EscapeDataString(property)}")}");
        await calls.WaitAsync(CallKind.Bookings, ct);
        JsonElement answer = await SendAsync(HttpMethod.Get, url, null, null, ct);
        return answer.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array
            ? [.. data.EnumerateArray()]
            : throw new ChannexException("Channex's list of bookings could not be read.", down: true);
    }

    public async Task AcknowledgeAsync(string revision, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Post, $"booking_revisions/{Uri.EscapeDataString(revision)}/ack", null, CallKind.BookingsLater, ct);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.NotFound)
        {
            // It is no longer waiting, which is what was asked for.
        }
    }

    /// <summary>A key for the page where the owner links their accounts. It works once, within 15 minutes, for this group only.</summary>
    public async Task<Uri> LinkPageAsync(string property, string group, CancellationToken ct)
    {
        // No name of the user is given away: Channex only shows it in its own log.
        var body = new JsonObject { ["one_time_token"] = new JsonObject { ["property_id"] = property, ["group_id"] = group, ["username"] = "House owner" } };
        JsonElement answer = await SendAsync(HttpMethod.Post, "auth/one_time_token", body, CallKind.Other, ct);
        string token = answer.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
                       && data.TryGetProperty("token", out JsonElement t) && t.GetString() is { Length: > 0 } made
            ? made
            : throw new ChannexException("Channex gave no key for its page.");
        return new Uri(http.BaseAddress!, "/auth/exchange?app_mode=headless&redirect_to=/channels&channels=ABB,BDC"
            + $"&property_id={Uri.EscapeDataString(property)}&group_id={Uri.EscapeDataString(group)}&oauth_session_key={Uri.EscapeDataString(token)}");
    }

    public async Task JoinGroupAsync(string group, string property, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Post, $"groups/{Uri.EscapeDataString(group)}/properties/{Uri.EscapeDataString(property)}", null, CallKind.Other, ct);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.UnprocessableEntity)
        {
            // It is in the group already.
        }
    }

    /// <summary>Disconnects a platform's account for good. An active one is refused, so it is switched off first.</summary>
    public async Task RemoveAccountAsync(string account, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Post, $"channels/{Uri.EscapeDataString(account)}/deactivate", null, CallKind.OtherLater, ct);
        }
        catch (ChannexException e) when (e is { Down: false, NotSent: false, Status: not HttpStatusCode.TooManyRequests })
        {
            // It is off already, or gone. Removing it says which.
        }
        await RemoveAsync($"channels/{Uri.EscapeDataString(account)}", ct);
    }

    /// <summary>Removes a property for good, with everything Channex keeps about it, also when a platform is still connected.</summary>
    public Task RemovePropertyAsync(string property, CancellationToken ct) => RemoveAsync($"properties/{Uri.EscapeDataString(property)}?force=true", ct);

    public Task RemoveGroupAsync(string group, CancellationToken ct) => RemoveAsync($"groups/{Uri.EscapeDataString(group)}", ct);

    private async Task RemoveAsync(string url, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Delete, url, null, CallKind.OtherLater, ct);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.NotFound)
        {
            // It is not there, which is what was asked for.
        }
    }

    public async Task<bool> HasPropertyAsync(string property, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Get, $"properties/{Uri.EscapeDataString(property)}", null, CallKind.Other, ct);
            return true;
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    /// <summary>A list, page by page to its end. Whoever stops earlier has not read it all. Each page waits for its turn.</summary>
    public async IAsyncEnumerable<IReadOnlyList<JsonElement>> ListAsync(string url, CallKind kind, [EnumeratorCancellation] CancellationToken ct)
    {
        string? before = null;
        for (int page = 1; ; page++)
        {
            string at = string.Create(CultureInfo.InvariantCulture, $"{url}{(url.Contains('?', StringComparison.Ordinal) ? '&' : '?')}pagination[limit]={FeedPage}&pagination[page]={page}");
            await calls.WaitAsync(kind, ct);
            JsonElement answer = await SendAsync(HttpMethod.Get, at, null, null, ct);
            if (!answer.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            {
                throw new ChannexException("Channex's answer could not be read.");
            }
            if (data.GetArrayLength() > 0)
            {
                string first = data[0].GetRawText();
                if (first == before)
                {
                    throw new ChannexException("Channex gave the same page twice.");
                }
                before = first;
                yield return [.. data.EnumerateArray()];
            }
            if (data.GetArrayLength() < FeedPage)
            {
                yield break;
            }
        }
    }

    /// <summary>Asks for the bookings an account already has. They arrive like new ones, some minutes later.</summary>
    public Task ImportAsync(string account, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"channels/{Uri.EscapeDataString(account)}/execute/load_future_reservations", [], CallKind.Other, ct);

    /// <summary>Answers a guest. Returns what is decided now: a request answered before keeps its first answer.</summary>
    public async Task<string?> ResolveAsync(string request, JsonObject resolution, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, $"live_feed/{Uri.EscapeDataString(request)}/resolve", new JsonObject { ["resolution"] = resolution }, CallKind.Bookings, ct);
        JsonElement at = answer;
        foreach (string name in (string[])["data", "attributes", "payload", "resolution"])
        {
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(name, out at))
            {
                return null;
            }
        }
        return at.ValueKind == JsonValueKind.String ? at.GetString() : null;
    }

    /// <summary>Switches on Channex's app for a property's guests: their reviews and messages. It may cost money there.</summary>
    public async Task SwitchGuestsOnAsync(string property, CancellationToken ct)
    {
        await calls.WaitAsync(CallKind.Reviews, ct);
        try
        {
            await SendAsync(HttpMethod.Post, "applications/install", new JsonObject
            {
                ["application_installation"] = new JsonObject { ["property_id"] = property, ["application_code"] = "channex_messages" },
            }, null, ct);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.UnprocessableEntity)
        {
            // It is on already.
        }
    }

    /// <summary>Posts the owner's reply under a review, where everyone can read it.</summary>
    public Task ReplyAsync(string review, string text, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"reviews/{Uri.EscapeDataString(review)}/reply", new JsonObject { ["reply"] = new JsonObject { ["reply"] = text } }, CallKind.Reply, ct);

    public Task<JsonElement> ThreadAsync(string thread, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"message_threads/{Uri.EscapeDataString(thread)}", null, CallKind.Messages, ct);

    /// <summary>A page of what was said in a conversation, the newest first.</summary>
    public async Task<IReadOnlyList<JsonElement>> MessagesAsync(string thread, int page, CancellationToken ct)
    {
        string url = string.Create(CultureInfo.InvariantCulture,
            $"message_threads/{Uri.EscapeDataString(thread)}/messages?order[inserted_at]=desc&pagination[limit]={FeedPage}&pagination[page]={page}");
        JsonElement answer = await SendAsync(HttpMethod.Get, url, null, CallKind.Messages, ct);
        return answer.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array
            ? [.. data.EnumerateArray()]
            : throw new ChannexException("Channex's list of messages could not be read.");
    }

    /// <summary>Sends the owner's answer to the guest. Returns the id it got, when Channex tells it.</summary>
    public async Task<string?> WriteAsync(string thread, string text, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, $"message_threads/{Uri.EscapeDataString(thread)}/messages",
            new JsonObject { ["message"] = new JsonObject { ["message"] = text } }, CallKind.Messages, ct);
        return PlatformBooking.Text(PlatformBooking.Object(answer, "data"), "id");
    }

    /// <summary>Opens a file that came with a message, or is told where it is. The caller closes the answer.</summary>
    /// <param name="path">As Channex wrote it: below its attachments and nowhere else, because this call carries the key.</param>
    public async Task<HttpResponseMessage> AttachmentAsync(string path, CancellationToken ct)
    {
        await calls.TakeAsync(CallKind.Messages, ct);
        try
        {
            HttpResponseMessage r = await http.GetAsync(new Uri(path, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, ct);
            if (r.IsSuccessStatusCode || r.Headers.Location is not null)
            {
                return r;
            }
            using (r)
            {
                throw new ChannexException($"Channex did not give the file ({(int)r.StatusCode}).", status: r.StatusCode);
            }
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ChannexException("Channex did not give the file.", inner: e);
        }
    }

    /// <param name="kind">Null: it was counted already.</param>
    private async Task<JsonElement> SendAsync(HttpMethod method, string url, JsonObject? body, CallKind? kind, CancellationToken ct)
    {
        if (kind is { } k)
        {
            await calls.TakeAsync(k, ct);
        }
        CallGroup group = url.StartsWith("booking_revisions", StringComparison.Ordinal) || url.StartsWith("live_feed", StringComparison.Ordinal) ? CallGroup.Bookings
            : url.StartsWith("reviews", StringComparison.Ordinal) || url.StartsWith("applications", StringComparison.Ordinal) ? CallGroup.Reviews
            : url.StartsWith("message_threads", StringComparison.Ordinal) ? CallGroup.Messages
            : CallGroup.Other;
        try
        {
            JsonElement answer = await CallAsync(method, url, body, group, ct);
            await calls.WorkedAsync(group, ct);
            return answer;
        }
        catch (ChannexException e)
        {
            await calls.FailedAsync(group, e);
            throw;
        }
    }

    private async Task<JsonElement> CallAsync(HttpMethod method, string url, JsonObject? body, CallGroup group, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, ct);
            string text = await response.Content.ReadAsStringAsync(ct);
            JsonElement answer = Parse(text);
            return response.IsSuccessStatusCode ? answer : throw Refused(response, answer, group);
        }
        catch (HttpRequestException e)
        {
            throw new ChannexException("Channex could not be reached.", down: true, inner: e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ChannexException("Channex did not answer in time.", down: true, inner: e);
        }
    }

    private static JsonElement Parse(string text)
    {
        try
        {
            using JsonDocument d = JsonDocument.Parse(text);
            return d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement.Clone() : Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static ChannexException Refused(HttpResponseMessage r, JsonElement answer, CallGroup group)
    {
        if (group == CallGroup.Messages && r.StatusCode is (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
        {
            // Channex says the same about one conversation that this key may not see, or one house without the app.
            return new ChannexException("Channex does not open this conversation.", status: r.StatusCode);
        }
        if (r.StatusCode == HttpStatusCode.Forbidden && group == CallGroup.Reviews)
        {
            // Channex says the same when only its reviews are not switched on for a house. The key may be fine.
            return new ChannexException("Channex's reviews are not switched on.", status: r.StatusCode);
        }
        TimeSpan? wait = r.Headers.RetryAfter?.Delta;
        if (r.StatusCode == HttpStatusCode.TooManyRequests)
        {
            bool one = answer.TryGetProperty("errors", out JsonElement asked) && asked.ValueKind == JsonValueKind.Object
                       && asked.TryGetProperty("details", out JsonElement of) && of.ValueKind == JsonValueKind.Object && of.TryGetProperty("id", out _);
            return new ChannexException("Channex asked to slow down.", retryAfter: wait ?? TimeSpan.FromMinutes(1), status: r.StatusCode, oneHouse: one);
        }
        if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new ChannexException("Channex refused the API key.", down: true, status: r.StatusCode);
        }
        if ((int)r.StatusCode >= 500)
        {
            return new ChannexException($"Channex has a problem ({(int)r.StatusCode}).", down: true, retryAfter: wait, status: r.StatusCode);
        }
        string why = "";
        if (answer.TryGetProperty("errors", out JsonElement e) && e.ValueKind == JsonValueKind.Object)
        {
            why = e.TryGetProperty("details", out JsonElement d) && d.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? d.GetRawText()
                : e.TryGetProperty("title", out JsonElement t) ? t.ToString() : "";
        }
        return new ChannexException($"Channex refused it ({(int)r.StatusCode}). {why}".TrimEnd(), retryAfter: wait, status: r.StatusCode);
    }
}
