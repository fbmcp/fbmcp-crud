// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Fbmcp.Crud.RealEstate.Api;
using Fbmcp.Crud.RealEstate.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Fbmcp.Crud.RealEstate.Tests;

/// <summary>Every call the API has, made by a user who is not the owner. A new call is tried without being listed here.</summary>
public sealed partial class SeparateOwnersTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const string Guest = "Guest of Alice";
    private const string Period = "?from=2026-03-01&to=2026-05-01";

    /// <summary>Called by the booking platforms with their own secret, not by a user.</summary>
    private static readonly string[] NotForUsers = ["api/v1/channel-events"];

    [Fact]
    public async Task No_call_shows_or_changes_the_house_of_another_owner()
    {
        HttpClient owner = api.As("sep-alice");
        HttpClient other = api.As("sep-bob");
        HouseDto house = await (await owner.Post("/api/v1/houses", new HouseInput("House of Alice", "1 Shore Road", "bn1 1aa", PropertyType.Flat,
            Tenure.Leasehold, 2, 100_000m, new DateOnly(2024, 5, 1), RentalMode.ShortLet, 120m, null, null, Currency: "GBP"))).Read<HouseDto>();
        string mine = $"/api/v1/houses/{house.Id}";
        BookingDto booking = await (await owner.Post(mine + "/bookings",
            new BookingInput(Guest, new(2026, 4, 1), new(2026, 4, 5), 2, BookingChannel.Airbnb, 500m, 100m, BookingStatus.Confirmed, null))).Read<BookingDto>();
        string before = await Everything(owner, mine);
        Assert.Contains(Guest, before, StringComparison.Ordinal);

        List<(string Method, string Template)> routes = [.. api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods[0] ?? "", e.RoutePattern.RawText!.TrimStart('/')))
            .Where(r => r.Item2.StartsWith("api/v1/", StringComparison.Ordinal) && !NotForUsers.Contains(r.Item2))];
        Assert.True(routes.Count > 35, $"{routes.Count} calls");

        var wrong = new List<string>();
        foreach ((string method, string template) in routes)
        {
            // The first id is the house, a second one the booking in it.
            var ids = new Queue<Guid>([house.Id, booking.Id]);
            bool ofAHouse = template.StartsWith("api/v1/houses/{", StringComparison.Ordinal);
            string path = "/" + Parameter().Replace(template, _ => ids.Dequeue().ToString());
            using var request = new HttpRequestMessage(new HttpMethod(method), path + (method == "GET" ? Period : ""));
            if (method is "POST" or "PUT") request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using HttpResponseMessage r = await other.SendAsync(request);
            string body = await r.Content.ReadAsStringAsync();
            bool ok = (method, ofAHouse) switch
            {
                ("GET" or "DELETE", true) => r.StatusCode == HttpStatusCode.NotFound,
                // A body that is not valid may be refused before the house is looked up.
                (_, true) => r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest,
                ("GET", false) => r.StatusCode == HttpStatusCode.OK,
                _ => true,
            };
            if (!ok || body.Contains("Alice", StringComparison.Ordinal) || body.Contains(house.Id.ToString(), StringComparison.Ordinal))
            {
                wrong.Add($"{method} {template}: {(int)r.StatusCode} {body}");
            }
        }

        Assert.Equal([], wrong);
        Assert.Equal(before, await Everything(owner, mine));
    }

    private static async Task<string> Everything(HttpClient owner, string house) =>
        await owner.GetStringAsync(house) + await owner.GetStringAsync(house + "/bookings") + await owner.GetStringAsync("/api/v1/calendar" + Period);

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();
}
