// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

internal enum MailAnswer
{
    Taken,

    /// <summary>The address got too many lately.</summary>
    TooMany,

    /// <summary>Nobody has this account any more.</summary>
    Nobody,

    /// <summary>The service that sends emails does not answer, or this installation has none.</summary>
    Unavailable,
}

/// <summary>What changed for someone who cleans. Numbers only: an email never says at which house or for which guest.</summary>
public sealed record CleaningNews(int Added, int Moved, int Cancelled, int Urgent, int Tomorrow, int TomorrowUrgent);

/// <summary>The emails that this service asks for. Another service writes and sends them, so nothing an owner typed can get into one.</summary>
internal interface IPortalMail
{
    /// <summary>Whether this installation sends emails.</summary>
    bool Available { get; }

    Task<MailAnswer> InviteAsync(string email, HouseRole role, string token, DateTimeOffset expiresAt, CancellationToken ct);

    /// <summary>To the address of the account of <paramref name="userId"/>.</summary>
    Task<MailAnswer> TellAsync(string userId, CleaningNews news, CancellationToken ct);
}

/// <summary>Asks fbmcp-accounts (<c>Accounts:Url</c>).</summary>
internal sealed partial class PortalMail(HttpClient http, ILogger<PortalMail> log) : IPortalMail
{
    public bool Available => http.BaseAddress is not null;

    public Task<MailAnswer> InviteAsync(string email, HouseRole role, string token, DateTimeOffset expiresAt, CancellationToken ct) =>
        PostAsync("internal/v1/mail/invitation", new { email, role, token, expiresAt }, ct);

    public Task<MailAnswer> TellAsync(string userId, CleaningNews news, CancellationToken ct) => PostAsync("internal/v1/mail/cleanings", new { userId, news }, ct);

    private async Task<MailAnswer> PostAsync<T>(string path, T body, CancellationToken ct)
    {
        if (!Available)
        {
            return MailAnswer.Unavailable;
        }
        try
        {
            using HttpResponseMessage r = await http.PostAsJsonAsync(path, body, CrudHost.Json, ct);
            if (r.IsSuccessStatusCode)
            {
                return MailAnswer.Taken;
            }
            if (r.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.NotFound)
            {
                return r.StatusCode == HttpStatusCode.NotFound ? MailAnswer.Nobody : MailAnswer.TooMany;
            }
            LogRefused(log, (int)r.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogDown(log, e.Message);
        }
        return MailAnswer.Unavailable;
    }

    [LoggerMessage(1, LogLevel.Error, "fbmcp-accounts did not take an email ({Status}).")]
    private static partial void LogRefused(ILogger log, int status);

    [LoggerMessage(2, LogLevel.Error, "fbmcp-accounts does not answer: {Reason}")]
    private static partial void LogDown(ILogger log, string reason);
}
