// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>Every call of /api/v1, made with every role.</summary>
public class PermissionTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Theory]
    [InlineData("")]
    [InlineData("member")]
    [InlineData("viewer")]
    [InlineData("operator")]
    [InlineData("admin")]
    public async Task Every_role_uses_its_own_records_and_only_admins_choose_the_AI(string role)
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
            bool may = id.EndsWith("Ai", StringComparison.Ordinal) ? role == "admin"
                // What an owner allowed is for the support, and not for everyone who has houses.
                : id is "listOpenSupportVisits" or "openSupportVisit" or "getSupportHouse" ? role is "operator" or "admin"
                // Who was only invited lets nobody else in.
                : id is "inviteToTeam" or "updateTeamPerson" or "removeCoOwner" or "allowSupport" ? role is not ("" or "member")
                : role.Length > 0;
            if (may != (r.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))) wrong.Add($"{id}: {(int)r.StatusCode}");
        }
        Assert.Equal([], wrong);
        Assert.Equal(role.Length == 0 ? HttpStatusCode.Forbidden : HttpStatusCode.OK, (await c.GetAsync("/openapi/crud.json")).StatusCode);
    }
}
