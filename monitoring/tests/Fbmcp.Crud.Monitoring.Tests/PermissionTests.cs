// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Fbmcp.Auth.Identity;
using Fbmcp.Auth.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.Monitoring.Tests;

/// <summary>Every call of /api/v1, made with every role.</summary>
public class PermissionTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    // Written out here on purpose, and not read from the list the API uses.
    private static bool Allowed(string id, string role) => id switch
    {
        "getIncidentConfig" or "getIncidentSummary" or "listIncidents" or "getIncident" => role.Length > 0,
        "createIncident" or "updateIncident" or "addIncidentComment" or "addIncidentEvidence" or "deleteIncidentEvidence" or "syncIncident" =>
            role is "operator" or "admin",
        _ => role == "admin",
    };

    [Theory]
    [InlineData("")]
    [InlineData("viewer")]
    [InlineData("operator")]
    [InlineData("admin")]
    public async Task Operators_handle_incidents_and_only_admins_set_them_up(string role)
    {
        using HttpClient c = api.As("ann", role);
        var wrong = new List<string>();
        List<RouteEndpoint> calls = [.. api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/v1/", StringComparison.Ordinal)
                && e.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null)];
        Assert.NotEmpty(calls);
        foreach (RouteEndpoint e in calls)
        {
            string method = e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods[0];
            string id = e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName;
            string path = string.Join('/', e.RoutePattern.RawText!.Trim('/').Split('/').Select(p => !p.StartsWith('{') ? p : p.Contains(":guid", StringComparison.Ordinal) ? Guid.Empty.ToString() : "1"));
            using var request = new HttpRequestMessage(new HttpMethod(method), "/" + path);
            if (method is "POST" or "PUT" or "PATCH") request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using HttpResponseMessage r = await c.SendAsync(request);
            if (Allowed(id, role) != (r.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))) wrong.Add($"{id}: {(int)r.StatusCode}");
        }
        Assert.Equal([], wrong);
        Assert.Equal(role.Length == 0 ? HttpStatusCode.Forbidden : HttpStatusCode.OK, (await c.GetAsync("/openapi/crud.json")).StatusCode);
    }

    [Fact]
    public async Task Only_fbmcp_c_opens_and_resolves_the_incidents_of_alerts()
    {
        const string path = "/internal/v1/incidents";
        object alert = new { workspaceSlug = "alerts", title = "ATM 7 is out", severity = "high", alertFingerprint = "f-1", autoCreated = true };
        foreach (string other in (string[])[ServiceNames.Gateway, ServiceNames.Proxy, ServiceNames.Assist, TestCaller.Local])
        {
            using HttpClient admin = api.As("ann", "admin");
            admin.DefaultRequestHeaders.Add(TestCaller.Header, other);
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(path, alert)).StatusCode);
        }

        using HttpClient setup = api.As("ann", "admin");
        (await setup.PutAsJsonAsync("/api/v1/incidents/config", new { enabled = true, mode = "native", workspaceSlug = "alerts" })).EnsureSuccessStatusCode();
        using HttpClient core = api.CreateClient();
        core.DefaultRequestHeaders.Add(TestCaller.Header, ServiceNames.Core);
        using HttpResponseMessage created = await core.PostAsJsonAsync(path, alert);
        JsonNode incident = (await created.Content.ReadFromJsonAsync<JsonNode>())!;
        Assert.Equal((HttpStatusCode.Created, "Alert rules"), (created.StatusCode, (string)incident["reporterName"]!));
        string one = $"{path}/{(string)incident["id"]!}";
        Assert.Equal(HttpStatusCode.OK, (await core.PatchAsJsonAsync(one, new { version = (int)incident["version"]!, status = "resolved" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await core.PostAsJsonAsync(one + "/comments", new { body = "Recovered." })).StatusCode);
        Assert.Equal("resolved", (string)(await core.GetFromJsonAsync<JsonNode>(one))!["status"]!);
        // Nothing else is open to it: not the calls of users, and not deleting.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await core.DeleteAsync(one)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await core.GetAsync("/api/v1/incidents")).StatusCode);
    }

    [Fact]
    public async Task A_bridge_names_the_public_address_of_its_webhook_and_not_the_one_inside()
    {
        using HttpClient admin = api.As("ann", "admin");
        using HttpResponseMessage created = await admin.PostAsJsonAsync("/api/v1/incidents/bridges", new
        {
            name = "Jira",
            provider = "jira",
            baseUrl = "https://jira.test",
            authType = "bearer",
            syncDirection = "bidirectional",
            pollingIntervalSeconds = 300,
            enabled = false,
            statusMap = new { },
            severityMap = new { },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonNode bridge = (await created.Content.ReadFromJsonAsync<JsonNode>())!;
        string expected = $"https://incidents.test/api/v1/incidents/bridges/{(string)bridge["id"]!}/webhook";
        Assert.Equal(expected, (string)bridge["webhookUrl"]!);
        Assert.Equal(expected, (string)(await admin.GetFromJsonAsync<JsonArray>("/api/v1/incidents/bridges"))![0]!["webhookUrl"]!);
    }
}
