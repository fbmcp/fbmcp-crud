// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text;
using Fbmcp.Crud.Monitoring.Api;
using Fbmcp.Crud.Monitoring.Api.Bridges;
using Fbmcp.Crud.Monitoring.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace Fbmcp.Crud.Monitoring.Tests;

public class BridgeUnitTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public void SecretProtector_roundtrips_and_verifies_hmac()
    {
        SecretProtector protector = new(new EphemeralDataProtectionProvider());
        string cipher = protector.Protect("jira-api-token-123");
        Assert.NotEqual("jira-api-token-123", cipher);
        Assert.Equal("jira-api-token-123", protector.Unprotect(cipher));

        string hex = SecretProtector.ComputeHmacSha256Hex("top-secret", "{\"ok\":true}");
        Assert.True(SecretProtector.FixedTimeEqualsHex(hex, "sha256=" + hex));
        Assert.False(SecretProtector.FixedTimeEqualsHex(hex, "sha256=deadbeef"));
    }

    [Fact]
    public async Task JiraBridge_creates_issue_and_parses_signed_webhook()
    {
        StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("{\"id\":\"10042\",\"key\":\"OPS-412\"}", Encoding.UTF8, "application/json"),
        });
        JiraIncidentBridge bridge = new(new StubFactory(handler));

        BridgeConnection conn = new()
        {
            Id = Guid.NewGuid(),
            Name = "Jira Cloud",
            Provider = BridgeProvider.Jira,
            BaseUrl = "https://org.atlassian.net",
            AuthType = "basic_api_token",
            Username = "ops@example.com",
            ProjectKey = "OPS",
            IssueType = "Incident",
            StatusMapJson = Mapping.SerializeJson(new Dictionary<string, string>
            {
                ["open"] = "To Do",
                ["investigating"] = "In Progress",
                ["resolved"] = "Done",
            }),
            SeverityMapJson = Mapping.SerializeJson(new Dictionary<string, string>
            {
                ["critical"] = "Highest",
            }),
        };

        Incident incident = new()
        {
            Id = Guid.NewGuid(),
            Key = "INC-42",
            WorkspaceSlug = "ops",
            Title = "ATM-104 spike",
            Description = "4.8x usual events",
            Severity = IncidentSeverity.Critical,
            Status = IncidentStatus.Open,
        };

        ExternalIssueRef ext = await bridge.CreateIssueAsync(incident, conn, "secret-token", "https://portal.example", CancellationToken.None);
        Assert.Equal("10042", ext.ExternalId);
        Assert.Equal("OPS-412", ext.ExternalKey);
        Assert.Equal("https://org.atlassian.net/browse/OPS-412", ext.ExternalUrl);
        Assert.Single(handler.Requests);
        Assert.Equal("Basic", handler.Requests[0].Headers.Authorization?.Scheme);

        string webhookBody = """
        {
          "issue": { "id": "10042", "key": "OPS-412", "fields": { "status": { "name": "Done" } } },
          "comment": { "id": "c-9", "author": { "displayName": "Jane" }, "body": "Restarted service." }
        }
        """;
        HeaderDictionary headers = new()
        {
            ["X-Hub-Signature"] = "sha256=" + SecretProtector.ComputeHmacSha256Hex("secret-token", webhookBody),
        };
        ExternalWebhookChange? parsed = bridge.ParseWebhook(headers, webhookBody, conn, "secret-token");
        Assert.NotNull(parsed);
        Assert.Equal("10042", parsed.ExternalId);
        Assert.Equal(IncidentStatus.Resolved, parsed.MappedStatus);
        Assert.Equal("Jane", parsed.CommentAuthor);
        Assert.Equal("Restarted service.", parsed.CommentBody);

        // Invalid signature is rejected.
        HeaderDictionary badHeaders = new() { ["X-Hub-Signature"] = "sha256=bad" };
        Assert.Null(bridge.ParseWebhook(badHeaders, webhookBody, conn, "secret-token"));
        Assert.Null(bridge.ParseWebhook(headers, webhookBody, conn, null));
    }

    [Fact]
    public async Task WebhookBridge_signs_outbound_and_parses_inbound()
    {
        StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"externalId\":\"sn-7\",\"externalKey\":\"INC0007\",\"externalUrl\":\"https://sn.example/INC0007\"}", Encoding.UTF8, "application/json"),
        });
        WebhookIncidentBridge bridge = new(new StubFactory(handler));

        BridgeConnection conn = new()
        {
            Id = Guid.NewGuid(),
            Name = "ServiceNow Webhook",
            Provider = BridgeProvider.Webhook,
            BaseUrl = "https://hooks.example/incidents",
            AuthType = "hmac",
            StatusMapJson = "{}",
            SeverityMapJson = "{}",
        };
        Incident incident = new()
        {
            Id = Guid.NewGuid(),
            Key = "INC-7",
            WorkspaceSlug = "ops",
            Title = "Rule breach",
            Severity = IncidentSeverity.High,
            Status = IncidentStatus.Open,
        };

        ExternalIssueRef ext = await bridge.CreateIssueAsync(incident, conn, "wh-secret", null, CancellationToken.None);
        Assert.Equal("sn-7", ext.ExternalId);
        Assert.Equal("INC0007", ext.ExternalKey);
        Assert.True(handler.Requests[0].Headers.Contains("X-Fbmcp-Signature"));

        string inbound = "{\"externalId\":\"sn-7\",\"status\":\"mitigated\",\"commentId\":\"cm-1\",\"author\":\"Ops\",\"comment\":\"Mitigated\"}";
        HeaderDictionary headers = new()
        {
            ["X-Fbmcp-Signature"] = "sha256=" + SecretProtector.ComputeHmacSha256Hex("wh-secret", inbound),
        };
        ExternalWebhookChange? change = bridge.ParseWebhook(headers, inbound, conn, "wh-secret");
        Assert.Null(bridge.ParseWebhook(headers, inbound, conn, ""));
        Assert.NotNull(change);
        Assert.Equal(IncidentStatus.Mitigated, change.MappedStatus);
        Assert.Equal("Mitigated", change.CommentBody);
    }
}
