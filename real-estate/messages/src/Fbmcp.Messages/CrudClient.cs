// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Fbmcp.Crud.Hosting;
using Fbmcp.Messages.Data;

namespace Fbmcp.Messages;

/// <summary>The <c>Crud</c> settings: where fbmcp-crud's real-estate API is.</summary>
public sealed record CrudOptions(Uri BaseUrl)
{
    public static CrudOptions Read(IConfiguration config)
    {
        IConfigurationSection s = config.GetSection("Crud");
        if (!Uri.TryCreate(s["BaseUrl"]?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? url) || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("Crud:BaseUrl must be the https address of fbmcp-crud's real-estate API.");
        }
        return new CrudOptions(url);
    }
}

internal sealed record ThreadNews(string Id, long Version, bool Gone, string? OwnerId, Guid HouseId);

internal sealed record ThreadInfo(string Id, string? GuestName, string Platform, bool Closed);

internal sealed record Inquiry(DateOnly? CheckIn, DateOnly? CheckOut, int? Guests);

internal sealed record ThreadMessage(string Id, MessageFrom From, string? Text, DateTimeOffset At, IReadOnlyList<string> Files, Inquiry? Inquiry);

internal sealed record ThreadPage(IReadOnlyList<ThreadMessage> Messages, bool More);

/// <summary>What an answer to a guest may be based on. fbmcp-crud leaves out what this guest may not know.</summary>
/// <param name="Booked">They have a confirmed stay that is not over.</param>
internal sealed record ThreadHouse(bool Booked, DateOnly Today, ThreadHouseStay? Stay, IReadOnlyList<ThreadFact> Facts);

internal sealed record ThreadHouseStay(DateOnly CheckIn, DateOnly CheckOut, int? Guests, BookingStatus Status);

internal sealed record ThreadFact(string Text, string? Question, string? Caveat);

internal sealed record ThreadStay(string ThreadId, Guid HouseId, string HouseName, ConversationBooking? Booking);

public enum BookingStatus
{
    Confirmed,
    Tentative,
    Cancelled,
}

/// <summary>The stay a conversation is about, as it is now.</summary>
public sealed record ConversationBooking(Guid Id, string GuestName, DateOnly CheckIn, DateOnly CheckOut, BookingStatus Status);

internal enum WriteOutcome
{
    Sent,
    NotSent,
    Unknown,
}

internal sealed record WriteResult(WriteOutcome Outcome, string? MessageId, string? Error);

/// <summary>The signed-in owner's own token. There is none while a background task runs.</summary>
internal interface IOwnerToken
{
    string Value { get; }
}

/// <summary>
/// The calls to fbmcp-crud, the only service that talks to the booking platforms. This service signs in by itself only to read.
/// Whatever an owner does goes out with that owner's own sign-in, and fbmcp-crud checks it again.
/// </summary>
internal sealed class CrudClient(HttpClient http, IOwnerToken owner)
{
    private const string Threads = "internal/v1/message-threads";
    private const string Mine = "api/v1/message-threads";

    public async Task<IReadOnlyList<ThreadNews>> NewsAsync(int take, CancellationToken ct) =>
        await ReadAsync<List<ThreadNews>>(string.Create(CultureInfo.InvariantCulture, $"{Threads}/news?take={take}"), false, ct) ?? [];

    /// <summary>Asks to be told of every conversation again.</summary>
    public async Task AgainAsync(CancellationToken ct)
    {
        using HttpResponseMessage r = await SendAsync(HttpMethod.Post, $"{Threads}/news/again", null, false, ct);
        r.EnsureSuccessStatusCode();
    }

    /// <param name="ok">False: it could not be read. It is named again later.</param>
    public async Task TakenAsync(ThreadNews news, bool ok, CancellationToken ct)
    {
        using HttpResponseMessage r = await SendAsync(HttpMethod.Post, $"{Threads}/{Uri.EscapeDataString(news.Id)}/taken", new { news.Version, ok }, false, ct);
        r.EnsureSuccessStatusCode();
    }

    /// <summary>Null: the platform does not know it any more.</summary>
    public Task<ThreadInfo?> ThreadAsync(string id, CancellationToken ct) => ReadAsync<ThreadInfo>($"{Threads}/{Uri.EscapeDataString(id)}", false, ct);

    public Task<ThreadPage?> MessagesAsync(string id, int page, CancellationToken ct) =>
        ReadAsync<ThreadPage>(string.Create(CultureInfo.InvariantCulture, $"{Threads}/{Uri.EscapeDataString(id)}/messages?page={page}"), false, ct);

    /// <summary>Null: the conversation is gone.</summary>
    public Task<ThreadHouse?> HouseAsync(string id, CancellationToken ct) => ReadAsync<ThreadHouse>($"{Threads}/{Uri.EscapeDataString(id)}/house", false, ct);

    /// <summary>The ids under which the user owns houses together with others.</summary>
    public async Task<IReadOnlyList<string>> OwnersAsync(CancellationToken ct) =>
        // There is always an answer, if only with the user alone.
        await ReadAsync<List<string>>($"{Mine}/owners", true, ct) ?? throw new HttpRequestException("fbmcp-crud has no answer about who owns houses together.");

    /// <summary>Whether guests' messages are read at all.</summary>
    public async Task<bool> OnAsync(CancellationToken ct) => (await ReadAsync<Status>($"{Mine}/status", true, ct))?.On == true;

    public async Task<IReadOnlyList<ThreadStay>> StaysAsync(IEnumerable<string> ids, CancellationToken ct)
    {
        string query = string.Join('&', ids.Select(i => "id=" + Uri.EscapeDataString(i)));
        return query.Length == 0 ? [] : await ReadAsync<List<ThreadStay>>($"{Mine}/stays?{query}", true, ct) ?? [];
    }

    public async Task<IReadOnlyList<ThreadStay>> OfBookingAsync(Guid booking, CancellationToken ct) =>
        await ReadAsync<List<ThreadStay>>($"{Mine}/stays?bookingId={booking}", true, ct) ?? [];

    public async Task CheckAsync(CancellationToken ct)
    {
        using HttpResponseMessage r = await SendAsync(HttpMethod.Post, $"{Mine}/check", null, true, ct);
        r.EnsureSuccessStatusCode();
    }

    /// <summary>Sends the owner's text once. No clear answer is no failure: it may have arrived.</summary>
    public async Task<WriteResult> WriteAsync(string id, string text)
    {
        try
        {
            using HttpResponseMessage r = await SendAsync(HttpMethod.Post, $"{Mine}/{Uri.EscapeDataString(id)}/messages", new { text }, true, CancellationToken.None);
            return r.StatusCode switch
            {
                HttpStatusCode.OK => await r.Content.ReadFromJsonAsync<WriteResult>(CrudHost.Json, CancellationToken.None) ?? new WriteResult(WriteOutcome.Unknown, null, null),
                HttpStatusCode.NotFound => new WriteResult(WriteOutcome.NotSent, null, "The booking platform takes no messages in this conversation."),
                HttpStatusCode.TooManyRequests => new WriteResult(WriteOutcome.NotSent, null, "Too many messages are on their way at this moment. Try again in a minute."),
                HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new WriteResult(WriteOutcome.NotSent, null, "The message was not accepted."),
                _ => new WriteResult(WriteOutcome.Unknown, null, null),
            };
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or IOException)
        {
            return new WriteResult(WriteOutcome.Unknown, null, null);
        }
    }

    /// <summary>A file of a message. The caller closes the answer.</summary>
    public Task<HttpResponseMessage> FileAsync(string id, string path, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, $"{Mine}/{Uri.EscapeDataString(id)}/file?path={Uri.EscapeDataString(path)}", null, true, ct);

    private async Task<T?> ReadAsync<T>(string url, bool asOwner, CancellationToken ct)
        where T : class
    {
        using HttpResponseMessage r = await SendAsync(HttpMethod.Get, url, null, asOwner, ct);
        if (r.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<T>(CrudHost.Json, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, bool asOwner, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: CrudHost.Json);
        }
        if (asOwner)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Value);
        }
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private sealed record Status(bool On);
}
