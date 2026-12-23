// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using Fbmcp.Crud.Hotels.Api;

namespace Fbmcp.Crud.Hotels.Tests;

public sealed class HotelCrudTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Manages_properties_budgets_and_calendar_events_per_owner()
    {
        HttpClient gm = api.As("gm1");
        HttpClient other = api.As("gm2");

        PropertyDto prop = await (await gm.Post("/api/v1/properties",
            new PropertyRequest("RESORT", "Aegean Resort", 120, "EUR", new DateOnly(2026, 4, 1), new DateOnly(2026, 10, 31))))
            .Read<PropertyDto>();
        Assert.Equal("RESORT", prop.Code);
        Assert.Equal(120, prop.TotalRooms);

        // Tenant isolation: another user cannot see or modify gm1's property.
        List<PropertyDto> otherProps = await (await other.GetAsync("/api/v1/properties")).Read<List<PropertyDto>>();
        Assert.Empty(otherProps);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/properties/{prop.Id}/budgets")).StatusCode);

        // Upsert monthly budget
        BudgetDto b1 = await (await gm.Post($"/api/v1/properties/{prop.Id}/budgets",
            new BudgetRequest("2026-07", 82.5m, 210m, 173.25m, 644490m, 225000m)))
            .Read<BudgetDto>();
        Assert.Equal("2026-07", b1.Month);
        Assert.Equal(82.5m, b1.TargetOccupancy);

        // Update same month in place
        BudgetDto b2 = await (await gm.Post($"/api/v1/properties/{prop.Id}/budgets",
            new BudgetRequest("2026-07", 85.0m, 220m, 187.0m, 695640m, 250000m)))
            .Read<BudgetDto>();
        Assert.Equal(b1.Id, b2.Id);
        Assert.Equal(85.0m, b2.TargetOccupancy);

        // Add calendar / comp-set event
        CalendarEventDto ev = await (await gm.Post($"/api/v1/properties/{prop.Id}/events",
            new CalendarEventRequest(new DateOnly(2026, 7, 15), new DateOnly(2026, 7, 18), "Summer Festival", "event", 245m, "Peak demand")))
            .Read<CalendarEventDto>();
        Assert.Equal("Summer Festival", ev.Title);
        Assert.Equal(245m, ev.CompSetRate);

        List<CalendarEventDto> events = await (await gm.GetAsync($"/api/v1/properties/{prop.Id}/events")).Read<List<CalendarEventDto>>();
        Assert.Single(events);

        // Delete property cascades cleanly
        Assert.Equal(HttpStatusCode.NoContent, (await gm.DeleteAsync($"/api/v1/properties/{prop.Id}")).StatusCode);
    }
}
