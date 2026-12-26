// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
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

    /// <summary>Secret. The value Channex sends in <c>X-Channex-Webhook-Secret</c>. Without it bookings are asked for once a minute.</summary>
    public string? WebhookSecret { get; init; }

    public bool Enabled => !string.IsNullOrWhiteSpace(ApiKey);

    public static ChannexOptions Read(IConfiguration config)
    {
        IConfigurationSection s = config.GetSection("Channex");
        string? url = s["BaseUrl"];
        var o = new ChannexOptions { ApiKey = s["ApiKey"]?.Trim(), WebhookSecret = s["WebhookSecret"]?.Trim() };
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
}

/// <summary>A call Channex did not carry out.</summary>
/// <param name="down">Nothing else would work now either: no answer, an error of theirs, or a refused key.</param>
/// <param name="retryAfter">How long Channex asked to wait.</param>
public sealed class ChannexException(string message, bool down = false, TimeSpan? retryAfter = null, HttpStatusCode? status = null, Exception? inner = null)
    : Exception(message, inner)
{
    public bool Down { get; } = down;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>The calls to Channex's API that the sync needs. It decides nothing and never tries again by itself.</summary>
internal sealed class ChannexClient(HttpClient http)
{
    public const int FeedPage = 100;

    /// <summary>What an answer that is no JSON object reads as.</summary>
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    /// <summary>Makes a property, room type or rate plan. Returns its id.</summary>
    public async Task<string> CreateAsync(string collection, string name, JsonObject body, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, collection, new JsonObject { [name] = body }, ct);
        return answer.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
               && data.TryGetProperty("id", out JsonElement id) && id.GetString() is { Length: > 0 } made
            ? made
            : throw new ChannexException($"Channex gave no id for the new {name.Replace('_', ' ')}.");
    }

    public Task UpdatePropertyAsync(string id, JsonObject body, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"properties/{Uri.EscapeDataString(id)}", new JsonObject { ["property"] = body }, ct);

    /// <summary>Sends free nights (<c>availability</c>) or prices (<c>restrictions</c>). Returns Channex's task ids.</summary>
    public async Task<IReadOnlyList<string>> PushAsync(string endpoint, JsonArray values, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, endpoint, new JsonObject { ["values"] = values }, ct);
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

    /// <summary>A page of the booking versions that were not acknowledged yet, oldest first.</summary>
    public async Task<IReadOnlyList<JsonElement>> FeedAsync(int page, CancellationToken ct)
    {
        string url = string.Create(CultureInfo.InvariantCulture,
            $"booking_revisions/feed?order[inserted_at]=asc&pagination[limit]={FeedPage}&pagination[page]={page}");
        JsonElement answer = await SendAsync(HttpMethod.Get, url, null, ct);
        return answer.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array
            ? [.. data.EnumerateArray()]
            : throw new ChannexException("Channex's list of bookings could not be read.", down: true);
    }

    public async Task AcknowledgeAsync(string revision, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Post, $"booking_revisions/{Uri.EscapeDataString(revision)}/ack", null, ct);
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
        JsonElement answer = await SendAsync(HttpMethod.Post, "auth/one_time_token", body, ct);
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
            await SendAsync(HttpMethod.Post, $"groups/{Uri.EscapeDataString(group)}/properties/{Uri.EscapeDataString(property)}", null, ct);
        }
        catch (ChannexException e) when (e.Status == HttpStatusCode.UnprocessableEntity)
        {
            // It is in the group already.
        }
    }

    /// <summary>Every page of a list, up to <paramref name="pages"/>.</summary>
    public async Task<IReadOnlyList<JsonElement>> ListAsync(string url, int pages, CancellationToken ct)
    {
        List<JsonElement> all = [];
        for (int page = 1; page <= pages; page++)
        {
            string at = string.Create(CultureInfo.InvariantCulture, $"{url}{(url.Contains('?', StringComparison.Ordinal) ? '&' : '?')}pagination[limit]={FeedPage}&pagination[page]={page}");
            JsonElement answer = await SendAsync(HttpMethod.Get, at, null, ct);
            if (!answer.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            {
                throw new ChannexException("Channex's answer could not be read.");
            }
            all.AddRange(data.EnumerateArray());
            if (data.GetArrayLength() < FeedPage)
            {
                break;
            }
        }
        return all;
    }

    /// <summary>Asks for the bookings an account already has. They arrive like new ones, some minutes later.</summary>
    public Task ImportAsync(string account, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"channels/{Uri.EscapeDataString(account)}/execute/load_future_reservations", [], ct);

    /// <summary>Answers a guest. Returns what is decided now: a request answered before keeps its first answer.</summary>
    public async Task<string?> ResolveAsync(string request, JsonObject resolution, CancellationToken ct)
    {
        JsonElement answer = await SendAsync(HttpMethod.Post, $"live_feed/{Uri.EscapeDataString(request)}/resolve", new JsonObject { ["resolution"] = resolution }, ct);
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

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, JsonObject? body, CancellationToken ct)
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
            return response.IsSuccessStatusCode ? answer : throw Refused(response, answer);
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

    private static ChannexException Refused(HttpResponseMessage r, JsonElement answer)
    {
        TimeSpan? wait = r.Headers.RetryAfter?.Delta;
        if (r.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new ChannexException("Channex asked to slow down.", retryAfter: wait ?? TimeSpan.FromMinutes(1), status: r.StatusCode);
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
