// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Fbmcp.Crud.Monitoring.Data;

namespace Fbmcp.Crud.Monitoring.Api.Bridges;

public sealed record ExternalIssueRef(
    string ExternalId,
    string ExternalKey,
    string? ExternalUrl,
    string? ExternalStatusRaw);

public sealed record ExternalIssueSnapshot(
    string ExternalId,
    string ExternalKey,
    string? ExternalStatusRaw,
    IncidentStatus? MappedStatus,
    string? AssigneeName);

public sealed record ExternalWebhookChange(
    string ExternalId,
    string? ExternalKey,
    string? ExternalStatusRaw,
    IncidentStatus? MappedStatus,
    string? CommentId,
    string? CommentAuthor,
    string? CommentBody);

/// <summary>Pluggable bridge adapter to an external incident management system (Jira, Webhook, ServiceNow, PagerDuty).</summary>
public interface IIncidentBridge
{
    BridgeProvider Provider { get; }

    Task<BridgeTestResultDto> TestConnectionAsync(BridgeConnection bridge, string? secret, CancellationToken ct);

    Task<ExternalIssueRef> CreateIssueAsync(Incident incident, BridgeConnection bridge, string? secret, string? portalBaseUrl, CancellationToken ct);

    Task UpdateIssueAsync(Incident incident, ExternalIssueLink link, BridgeConnection bridge, string? secret, CancellationToken ct);

    Task AddCommentAsync(Incident incident, ExternalIssueLink link, IncidentTimelineEntry entry, BridgeConnection bridge, string? secret, CancellationToken ct);

    Task<ExternalIssueSnapshot?> FetchIssueAsync(ExternalIssueLink link, BridgeConnection bridge, string? secret, CancellationToken ct);

    ExternalWebhookChange? ParseWebhook(IHeaderDictionary headers, string body, BridgeConnection bridge, string? secret);
}

public sealed class BridgeRegistry(IEnumerable<IIncidentBridge> bridges)
{
    private readonly Dictionary<BridgeProvider, IIncidentBridge> _byProvider =
        bridges.ToDictionary(b => b.Provider);

    public IIncidentBridge? Resolve(BridgeProvider provider) =>
        _byProvider.TryGetValue(provider, out IIncidentBridge? bridge) ? bridge : null;
}

/// <summary>Jira Cloud (REST v3) and Jira Data Center (PAT) incident bridge adapter.</summary>
public sealed class JiraIncidentBridge(IHttpClientFactory httpFactory) : IIncidentBridge
{
    public BridgeProvider Provider => BridgeProvider.Jira;

    public async Task<BridgeTestResultDto> TestConnectionAsync(BridgeConnection bridge, string? secret, CancellationToken ct)
    {
        using HttpClient client = CreateClient(bridge, secret);
        string project = Uri.EscapeDataString(bridge.ProjectKey ?? string.Empty);
        string url = string.IsNullOrEmpty(project)
            ? "rest/api/3/myself"
            : $"rest/api/3/project/{project}/statuses";

        using HttpResponseMessage resp = await client.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return new BridgeTestResultDto(false, $"Jira answered HTTP {(int)resp.StatusCode}.", [], []);
        }

        List<string> statuses = [];
        if (!string.IsNullOrEmpty(project))
        {
            string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            statuses = ExtractJiraStatuses(raw);
        }
        return new BridgeTestResultDto(true, "Connected to Jira successfully.", statuses, ["Highest", "High", "Medium", "Low"]);
    }

    public async Task<ExternalIssueRef> CreateIssueAsync(
        Incident incident,
        BridgeConnection bridge,
        string? secret,
        string? portalBaseUrl,
        CancellationToken ct)
    {
        using HttpClient client = CreateClient(bridge, secret);
        Dictionary<string, string> sevMap = Mapping.ParseMap(bridge.SeverityMapJson);
        string priority = sevMap.TryGetValue(incident.Severity.ToString().ToLowerInvariant(), out string? mapped)
            ? mapped
            : "High";

        string descriptionText = BuildDescription(incident, portalBaseUrl);
        object payload = new
        {
            fields = new
            {
                project = new { key = bridge.ProjectKey ?? "OPS" },
                summary = $"[{incident.Key}] {incident.Title}",
                issuetype = new { name = string.IsNullOrWhiteSpace(bridge.IssueType) ? "Incident" : bridge.IssueType },
                priority = new { name = priority },
                description = new
                {
                    type = "doc",
                    version = 1,
                    content = new object[]
                    {
                        new
                        {
                            type = "paragraph",
                            content = new object[] { new { type = "text", text = descriptionText } },
                        },
                    },
                },
            },
        };

        using HttpResponseMessage resp = await client.PostAsJsonAsync("rest/api/3/issue", payload, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Jira create failed (HTTP {(int)resp.StatusCode}): {Truncate(body, 240)}");
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        string id = doc.RootElement.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N");
        string key = doc.RootElement.GetProperty("key").GetString() ?? id;
        string browseUrl = $"{bridge.BaseUrl.TrimEnd('/')}/browse/{key}";
        return new ExternalIssueRef(id, key, browseUrl, "Open");
    }

    public async Task UpdateIssueAsync(
        Incident incident,
        ExternalIssueLink link,
        BridgeConnection bridge,
        string? secret,
        CancellationToken ct)
    {
        using HttpClient client = CreateClient(bridge, secret);
        Dictionary<string, string> statusMap = Mapping.ParseMap(bridge.StatusMapJson);
        if (!statusMap.TryGetValue(incident.Status.ToString().ToLowerInvariant(), out string? targetStatus) ||
            string.IsNullOrWhiteSpace(targetStatus))
        {
            return;
        }

        string issueId = Uri.EscapeDataString(link.ExternalId);
        using HttpResponseMessage transResp = await client.GetAsync($"rest/api/3/issue/{issueId}/transitions", ct).ConfigureAwait(false);
        if (!transResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Jira transitions lookup failed (HTTP {(int)transResp.StatusCode}).");
        }

        string transBody = await transResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string? transitionId = FindTransitionId(transBody, targetStatus);
        if (transitionId is null)
        {
            return;
        }

        using HttpResponseMessage postResp = await client.PostAsJsonAsync(
            $"rest/api/3/issue/{issueId}/transitions",
            new { transition = new { id = transitionId } },
            ct).ConfigureAwait(false);
        if (!postResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Jira transition failed (HTTP {(int)postResp.StatusCode}).");
        }
    }

    public async Task AddCommentAsync(
        Incident incident,
        ExternalIssueLink link,
        IncidentTimelineEntry entry,
        BridgeConnection bridge,
        string? secret,
        CancellationToken ct)
    {
        using HttpClient client = CreateClient(bridge, secret);
        string issueId = Uri.EscapeDataString(link.ExternalId);
        object payload = new
        {
            body = new
            {
                type = "doc",
                version = 1,
                content = new object[]
                {
                    new
                    {
                        type = "paragraph",
                        content = new object[] { new { type = "text", text = $"[{entry.AuthorName} via Monitoring Portal] {entry.Body}" } },
                    },
                },
            },
        };
        using HttpResponseMessage resp = await client.PostAsJsonAsync($"rest/api/3/issue/{issueId}/comment", payload, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Jira comment failed (HTTP {(int)resp.StatusCode}).");
        }
    }

    public async Task<ExternalIssueSnapshot?> FetchIssueAsync(
        ExternalIssueLink link,
        BridgeConnection bridge,
        string? secret,
        CancellationToken ct)
    {
        using HttpClient client = CreateClient(bridge, secret);
        string issueId = Uri.EscapeDataString(link.ExternalId);
        using HttpResponseMessage resp = await client.GetAsync($"rest/api/3/issue/{issueId}?fields=status,assignee", ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        string key = root.TryGetProperty("key", out JsonElement k) ? k.GetString() ?? link.ExternalKey : link.ExternalKey;
        string? statusName = null;
        string? assignee = null;
        if (root.TryGetProperty("fields", out JsonElement fields))
        {
            if (fields.TryGetProperty("status", out JsonElement st) && st.TryGetProperty("name", out JsonElement sn))
            {
                statusName = sn.GetString();
            }
            if (fields.TryGetProperty("assignee", out JsonElement asg) && asg.ValueKind == JsonValueKind.Object &&
                asg.TryGetProperty("displayName", out JsonElement dn))
            {
                assignee = dn.GetString();
            }
        }
        return new ExternalIssueSnapshot(link.ExternalId, key, statusName, MapExternalStatus(bridge, statusName), assignee);
    }

    public ExternalWebhookChange? ParseWebhook(IHeaderDictionary headers, string body, BridgeConnection bridge, string? secret)
    {
        if (!string.IsNullOrEmpty(secret))
        {
            string? sig = headers["X-Hub-Signature"].FirstOrDefault() ?? headers["X-Fbmcp-Signature"].FirstOrDefault();
            string expected = SecretProtector.ComputeHmacSha256Hex(secret, body);
            if (!SecretProtector.FixedTimeEqualsHex(expected, sig))
            {
                return null;
            }
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        if (!root.TryGetProperty("issue", out JsonElement issue))
        {
            return null;
        }
        string? extId = issue.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() : null;
        string? extKey = issue.TryGetProperty("key", out JsonElement keyEl) ? keyEl.GetString() : null;
        if (string.IsNullOrEmpty(extId))
        {
            return null;
        }

        string? statusRaw = null;
        if (issue.TryGetProperty("fields", out JsonElement fields) &&
            fields.TryGetProperty("status", out JsonElement st) &&
            st.TryGetProperty("name", out JsonElement sn))
        {
            statusRaw = sn.GetString();
        }

        string? commentId = null;
        string? commentAuthor = null;
        string? commentBody = null;
        if (root.TryGetProperty("comment", out JsonElement comment) && comment.ValueKind == JsonValueKind.Object)
        {
            commentId = comment.TryGetProperty("id", out JsonElement cid) ? cid.GetString() : null;
            if (comment.TryGetProperty("author", out JsonElement author) &&
                author.TryGetProperty("displayName", out JsonElement dn))
            {
                commentAuthor = dn.GetString();
            }
            if (comment.TryGetProperty("body", out JsonElement cb) && cb.ValueKind == JsonValueKind.String)
            {
                commentBody = cb.GetString();
            }
        }

        return new ExternalWebhookChange(
            extId,
            extKey,
            statusRaw,
            MapExternalStatus(bridge, statusRaw),
            commentId,
            commentAuthor,
            commentBody);
    }

    private HttpClient CreateClient(BridgeConnection bridge, string? secret)
    {
        HttpClient client = httpFactory.CreateClient("incident-bridge");
        client.BaseAddress = new Uri(bridge.BaseUrl.TrimEnd('/') + "/");
        if (!string.IsNullOrEmpty(secret))
        {
            if (string.Equals(bridge.AuthType, "pat", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(bridge.AuthType, "oauth2", StringComparison.OrdinalIgnoreCase))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            }
            else
            {
                string raw = $"{bridge.Username ?? string.Empty}:{secret}";
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                    "Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)));
            }
        }
        return client;
    }

    internal static IncidentStatus? MapExternalStatus(BridgeConnection bridge, string? externalStatus)
    {
        if (string.IsNullOrWhiteSpace(externalStatus))
        {
            return null;
        }
        Dictionary<string, string> map = Mapping.ParseMap(bridge.StatusMapJson);
        foreach ((string canonical, string mapped) in map)
        {
            if (string.Equals(mapped, externalStatus, StringComparison.OrdinalIgnoreCase) &&
                Enum.TryParse<IncidentStatus>(canonical, ignoreCase: true, out IncidentStatus parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static string? FindTransitionId(string json, string targetStatus)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("transitions", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        foreach (JsonElement item in list.EnumerateArray())
        {
            string? toName = item.TryGetProperty("to", out JsonElement to) && to.TryGetProperty("name", out JsonElement n)
                ? n.GetString()
                : null;
            string? name = item.TryGetProperty("name", out JsonElement tn) ? tn.GetString() : null;
            if (string.Equals(toName, targetStatus, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, targetStatus, StringComparison.OrdinalIgnoreCase))
            {
                return item.TryGetProperty("id", out JsonElement id) ? id.GetString() : null;
            }
        }
        return null;
    }

    private static List<string> ExtractJiraStatuses(string json)
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }
            foreach (JsonElement type in doc.RootElement.EnumerateArray())
            {
                if (!type.TryGetProperty("statuses", out JsonElement statuses) || statuses.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (JsonElement st in statuses.EnumerateArray())
                {
                    if (st.TryGetProperty("name", out JsonElement n) && n.GetString() is { Length: > 0 } name)
                    {
                        result.Add(name);
                    }
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }
        return [.. result.OrderBy(s => s, StringComparer.OrdinalIgnoreCase)];
    }

    private static string BuildDescription(Incident incident, string? portalBaseUrl)
    {
        StringBuilder sb = new();
        if (!string.IsNullOrWhiteSpace(incident.Description))
        {
            sb.AppendLine(incident.Description.Trim());
            sb.AppendLine();
        }
        sb.AppendLine(CultureInfo.InvariantCulture, $"Portal Incident: {incident.Key} (Workspace: {incident.WorkspaceSlug})");
        if (!string.IsNullOrWhiteSpace(portalBaseUrl))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Open in Monitoring Portal: {portalBaseUrl.TrimEnd('/')}/w/{incident.WorkspaceSlug}/incidents/{incident.Id:D}");
        }
        if (incident.Evidence.Count > 0)
        {
            sb.AppendLine("Monitoring Evidence:");
            foreach (IncidentEvidence ev in incident.Evidence)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- [{ev.Kind}] {ev.Summary}");
            }
        }
        return sb.ToString().Trim();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>Generic signed HMAC-SHA256 webhook bridge for ServiceNow, PagerDuty, Opsgenie, Slack, or custom ITSM tools.</summary>
public sealed class WebhookIncidentBridge(IHttpClientFactory httpFactory) : IIncidentBridge
{
    public BridgeProvider Provider => BridgeProvider.Webhook;

    public async Task<BridgeTestResultDto> TestConnectionAsync(BridgeConnection bridge, string? secret, CancellationToken ct)
    {
        string body = Mapping.SerializeJson(new { @event = "bridge.test", bridgeId = bridge.Id.ToString("D") });
        using HttpResponseMessage resp = await SendSignedAsync(bridge, secret, body, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode
            ? new BridgeTestResultDto(true, $"Webhook endpoint answered HTTP {(int)resp.StatusCode}.", [], [])
            : new BridgeTestResultDto(false, $"Webhook endpoint answered HTTP {(int)resp.StatusCode}.", [], []);
    }

    public async Task<ExternalIssueRef> CreateIssueAsync(
        Incident incident,
        BridgeConnection bridge,
        string? secret,
        string? portalBaseUrl,
        CancellationToken ct)
    {
        string body = Mapping.SerializeJson(new
        {
            @event = "incident.created",
            incident = incident.ToDetailDto(),
            portalUrl = string.IsNullOrWhiteSpace(portalBaseUrl)
                ? null
                : $"{portalBaseUrl.TrimEnd('/')}/w/{incident.WorkspaceSlug}/incidents/{incident.Id:D}",
        });
        using HttpResponseMessage resp = await SendSignedAsync(bridge, secret, body, ct).ConfigureAwait(false);
        string respBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Webhook create failed (HTTP {(int)resp.StatusCode}).");
        }
        string extId = incident.Id.ToString("D");
        string extKey = incident.Key;
        string? extUrl = null;
        if (!string.IsNullOrWhiteSpace(respBody))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(respBody);
                if (doc.RootElement.TryGetProperty("externalId", out JsonElement idEl) && idEl.GetString() is { Length: > 0 } id)
                {
                    extId = id;
                }
                if (doc.RootElement.TryGetProperty("externalKey", out JsonElement keyEl) && keyEl.GetString() is { Length: > 0 } key)
                {
                    extKey = key;
                }
                if (doc.RootElement.TryGetProperty("externalUrl", out JsonElement urlEl))
                {
                    extUrl = urlEl.GetString();
                }
            }
            catch (JsonException)
            {
                // Non-JSON 2xx webhook response is allowed.
            }
        }
        return new ExternalIssueRef(extId, extKey, extUrl, incident.Status.ToString().ToLowerInvariant());
    }

    public async Task UpdateIssueAsync(
        Incident incident,
        ExternalIssueLink link,
        BridgeConnection bridge,
        string? secret,
        CancellationToken ct)
    {
        string body = Mapping.SerializeJson(new
        {
            @event = "incident.updated",
            externalId = link.ExternalId,
            externalKey = link.ExternalKey,
            incident = incident.ToDetailDto(),
        });
        using HttpResponseMessage resp = await SendSignedAsync(bridge, secret, body, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Webhook update failed (HTTP {(int)resp.StatusCode}).");
        }
    }

    public async Task AddCommentAsync(
        Incident incident,
        ExternalIssueLink link,
        IncidentTimelineEntry entry,
        BridgeConnection bridge,
        string? secret,
        CancellationToken ct)
    {
        string body = Mapping.SerializeJson(new
        {
            @event = "incident.commented",
            externalId = link.ExternalId,
            externalKey = link.ExternalKey,
            comment = entry.ToDto(),
        });
        using HttpResponseMessage resp = await SendSignedAsync(bridge, secret, body, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Webhook comment failed (HTTP {(int)resp.StatusCode}).");
        }
    }

    public Task<ExternalIssueSnapshot?> FetchIssueAsync(
        ExternalIssueLink link,
        BridgeConnection bridge,
        string? secret,
        CancellationToken ct) =>
        Task.FromResult<ExternalIssueSnapshot?>(null);

    public ExternalWebhookChange? ParseWebhook(IHeaderDictionary headers, string body, BridgeConnection bridge, string? secret)
    {
        if (!string.IsNullOrEmpty(secret))
        {
            string? sig = headers["X-Fbmcp-Signature"].FirstOrDefault();
            string expected = SecretProtector.ComputeHmacSha256Hex(secret, body);
            if (!SecretProtector.FixedTimeEqualsHex(expected, sig))
            {
                return null;
            }
        }
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        string? extId = root.TryGetProperty("externalId", out JsonElement idEl) ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(extId))
        {
            return null;
        }
        string? extKey = root.TryGetProperty("externalKey", out JsonElement keyEl) ? keyEl.GetString() : null;
        string? statusRaw = root.TryGetProperty("status", out JsonElement stEl) ? stEl.GetString() : null;
        IncidentStatus? mapped = JiraIncidentBridge.MapExternalStatus(bridge, statusRaw);
        if (mapped is null && statusRaw is not null && Enum.TryParse<IncidentStatus>(statusRaw, true, out IncidentStatus direct))
        {
            mapped = direct;
        }
        string? commentId = root.TryGetProperty("commentId", out JsonElement cid) ? cid.GetString() : null;
        string? commentAuthor = root.TryGetProperty("author", out JsonElement auth) ? auth.GetString() : null;
        string? commentBody = root.TryGetProperty("comment", out JsonElement cb) ? cb.GetString() : null;
        return new ExternalWebhookChange(extId, extKey, statusRaw, mapped, commentId, commentAuthor, commentBody);
    }

    private async Task<HttpResponseMessage> SendSignedAsync(BridgeConnection bridge, string? secret, string body, CancellationToken ct)
    {
        using HttpClient client = httpFactory.CreateClient("incident-bridge");
        using HttpRequestMessage req = new(HttpMethod.Post, bridge.BaseUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(secret))
        {
            req.Headers.Add("X-Fbmcp-Signature", "sha256=" + SecretProtector.ComputeHmacSha256Hex(secret, body));
        }
        return await client.SendAsync(req, ct).ConfigureAwait(false);
    }
}
