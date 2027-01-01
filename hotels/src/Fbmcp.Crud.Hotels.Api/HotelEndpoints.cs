// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Core;
using Fbmcp.Crud.Hosting;
using Fbmcp.Crud.Hotels.Data;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Hotels.Api;

public sealed record PropertyRequest(
    string Code,
    string Name,
    int TotalRooms,
    string Currency = "EUR",
    DateOnly? SeasonStart = null,
    DateOnly? SeasonEnd = null);

public sealed record PropertyDto(
    Guid Id,
    string Code,
    string Name,
    int TotalRooms,
    string Currency,
    DateOnly? SeasonStart,
    DateOnly? SeasonEnd,
    DateTimeOffset CreatedAt);

public sealed record BudgetRequest(
    string Month,
    decimal TargetOccupancy,
    decimal TargetAdr,
    decimal TargetRevPar,
    decimal BudgetRevenue,
    decimal BudgetGop);

public sealed record BudgetDto(
    Guid Id,
    Guid PropertyId,
    string Month,
    decimal TargetOccupancy,
    decimal TargetAdr,
    decimal TargetRevPar,
    decimal BudgetRevenue,
    decimal BudgetGop);

public sealed record CalendarEventRequest(
    DateOnly StartDate,
    DateOnly EndDate,
    string Title,
    string Category = "event",
    decimal? CompSetRate = null,
    string? Notes = null);

public sealed record CalendarEventDto(
    Guid Id,
    Guid PropertyId,
    DateOnly StartDate,
    DateOnly EndDate,
    string Title,
    string Category,
    decimal? CompSetRate,
    string? Notes);

internal static class HotelEndpoints
{
    public static void MapHotelEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder props = api.MapGroup("/properties").WithTags("Properties");
        props.MapGet("", ListProperties).WithName("listProperties");
        props.MapPost("", CreateProperty).WithName("createProperty");
        props.MapPut("/{id:guid}", UpdateProperty).WithName("updateProperty");
        props.MapDelete("/{id:guid}", DeleteProperty).WithName("deleteProperty");

        RouteGroupBuilder budgets = api.MapGroup("/properties/{propertyId:guid}/budgets").WithTags("Budgets");
        budgets.MapGet("", ListBudgets).WithName("listBudgets");
        budgets.MapPost("", UpsertBudget).WithName("upsertBudget");
        budgets.MapDelete("/{budgetId:guid}", DeleteBudget).WithName("deleteBudget");

        RouteGroupBuilder events = api.MapGroup("/properties/{propertyId:guid}/events").WithTags("Events");
        events.MapGet("", ListEvents).WithName("listEvents");
        events.MapPost("", CreateEvent).WithName("createEvent");
        events.MapDelete("/{eventId:guid}", DeleteEvent).WithName("deleteEvent");
    }

    private static async Task<IResult> ListProperties(ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        List<PropertyDto> list = await db.Properties.OwnedBy(user.Caller().Id).AsNoTracking()
            .OrderBy(p => p.Code)
            .Select(p => new PropertyDto(p.Id, p.Code, p.Name, p.TotalRooms, p.Currency, p.SeasonStart, p.SeasonEnd, p.CreatedAt))
            .ToListAsync(ct);
        return Results.Ok(list);
    }

    private static async Task<IResult> CreateProperty(
        PropertyRequest req, ClaimsPrincipal user, HotelsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.Name) || req.TotalRooms < 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["property"] = ["code, name and non-negative totalRooms are required"] });
        string code = req.Code.Trim();
        if (await db.Properties.OwnedBy(user.Caller().Id).AnyAsync(p => p.Code == code, ct))
            return Results.Conflict(new { detail = $"Property '{code}' already exists." });

        var p = new HotelProperty
        {
            Id = Guid.CreateVersion7(),
            OwnerId = user.Caller().Id,
            Code = code,
            Name = req.Name.Trim(),
            TotalRooms = req.TotalRooms,
            Currency = string.IsNullOrWhiteSpace(req.Currency) ? "EUR" : req.Currency.Trim().ToUpperInvariant(),
            SeasonStart = req.SeasonStart,
            SeasonEnd = req.SeasonEnd,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Properties.Add(p);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/properties/{p.Id}",
            new PropertyDto(p.Id, p.Code, p.Name, p.TotalRooms, p.Currency, p.SeasonStart, p.SeasonEnd, p.CreatedAt));
    }

    private static async Task<IResult> UpdateProperty(
        Guid id, PropertyRequest req, ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        HotelProperty? p = await db.Properties.OwnedBy(user.Caller().Id).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.Name) || req.TotalRooms < 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["property"] = ["code, name and non-negative totalRooms are required"] });

        p.Code = req.Code.Trim();
        p.Name = req.Name.Trim();
        p.TotalRooms = req.TotalRooms;
        p.Currency = string.IsNullOrWhiteSpace(req.Currency) ? p.Currency : req.Currency.Trim().ToUpperInvariant();
        p.SeasonStart = req.SeasonStart;
        p.SeasonEnd = req.SeasonEnd;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new PropertyDto(p.Id, p.Code, p.Name, p.TotalRooms, p.Currency, p.SeasonStart, p.SeasonEnd, p.CreatedAt));
    }

    private static async Task<IResult> DeleteProperty(Guid id, ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        HotelProperty? p = await db.Properties.OwnedBy(user.Caller().Id).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return Results.NotFound();
        db.Properties.Remove(p);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListBudgets(Guid propertyId, ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        if (!await db.Properties.OwnedBy(user.Caller().Id).AnyAsync(p => p.Id == propertyId, ct))
            return Results.NotFound();
        List<BudgetDto> list = await db.Budgets.AsNoTracking()
            .Where(b => b.PropertyId == propertyId)
            .OrderBy(b => b.Month)
            .Select(b => new BudgetDto(b.Id, b.PropertyId, b.Month, b.TargetOccupancy, b.TargetAdr, b.TargetRevPar, b.BudgetRevenue, b.BudgetGop))
            .ToListAsync(ct);
        return Results.Ok(list);
    }

    private static async Task<IResult> UpsertBudget(
        Guid propertyId, BudgetRequest req, ClaimsPrincipal user, HotelsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Properties.OwnedBy(user.Caller().Id).AnyAsync(p => p.Id == propertyId, ct))
            return Results.NotFound();
        string month = req.Month.Trim();
        if (month.Length != 7 || month[4] != '-')
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["month"] = ["must be YYYY-MM"] });

        HotelBudget? existing = await db.Budgets.FirstOrDefaultAsync(b => b.PropertyId == propertyId && b.Month == month, ct);
        if (existing is null)
        {
            existing = new HotelBudget
            {
                Id = Guid.CreateVersion7(),
                PropertyId = propertyId,
                Month = month,
                CreatedAt = clock.GetUtcNow(),
            };
            db.Budgets.Add(existing);
        }
        existing.TargetOccupancy = req.TargetOccupancy;
        existing.TargetAdr = req.TargetAdr;
        existing.TargetRevPar = req.TargetRevPar;
        existing.BudgetRevenue = req.BudgetRevenue;
        existing.BudgetGop = req.BudgetGop;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new BudgetDto(existing.Id, existing.PropertyId, existing.Month, existing.TargetOccupancy, existing.TargetAdr, existing.TargetRevPar, existing.BudgetRevenue, existing.BudgetGop));
    }

    private static async Task<IResult> DeleteBudget(Guid propertyId, Guid budgetId, ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        IQueryable<HotelProperty> mine = db.Properties.OwnedBy(user.Caller().Id);
        HotelBudget? b = await db.Budgets.FirstOrDefaultAsync(x => x.Id == budgetId && x.PropertyId == propertyId && mine.Any(p => p.Id == propertyId), ct);
        if (b is null) return Results.NotFound();
        db.Budgets.Remove(b);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListEvents(Guid propertyId, ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        if (!await db.Properties.OwnedBy(user.Caller().Id).AnyAsync(p => p.Id == propertyId, ct))
            return Results.NotFound();
        List<CalendarEventDto> list = await db.Events.AsNoTracking()
            .Where(e => e.PropertyId == propertyId)
            .OrderBy(e => e.StartDate)
            .Select(e => new CalendarEventDto(e.Id, e.PropertyId, e.StartDate, e.EndDate, e.Title, e.Category, e.CompSetRate, e.Notes))
            .ToListAsync(ct);
        return Results.Ok(list);
    }

    private static async Task<IResult> CreateEvent(
        Guid propertyId, CalendarEventRequest req, ClaimsPrincipal user, HotelsDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Properties.OwnedBy(user.Caller().Id).AnyAsync(p => p.Id == propertyId, ct))
            return Results.NotFound();
        if (string.IsNullOrWhiteSpace(req.Title) || req.EndDate < req.StartDate)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["event"] = ["title is required and endDate must be >= startDate"] });

        var ev = new HotelCalendarEvent
        {
            Id = Guid.CreateVersion7(),
            PropertyId = propertyId,
            StartDate = req.StartDate,
            EndDate = req.EndDate,
            Title = req.Title.Trim(),
            Category = string.IsNullOrWhiteSpace(req.Category) ? "event" : req.Category.Trim(),
            CompSetRate = req.CompSetRate,
            Notes = req.Notes?.Trim(),
            CreatedAt = clock.GetUtcNow(),
        };
        db.Events.Add(ev);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/properties/{propertyId}/events/{ev.Id}",
            new CalendarEventDto(ev.Id, ev.PropertyId, ev.StartDate, ev.EndDate, ev.Title, ev.Category, ev.CompSetRate, ev.Notes));
    }

    private static async Task<IResult> DeleteEvent(Guid propertyId, Guid eventId, ClaimsPrincipal user, HotelsDbContext db, CancellationToken ct)
    {
        IQueryable<HotelProperty> mine = db.Properties.OwnedBy(user.Caller().Id);
        HotelCalendarEvent? ev = await db.Events.FirstOrDefaultAsync(x => x.Id == eventId && x.PropertyId == propertyId && mine.Any(p => p.Id == propertyId), ct);
        if (ev is null) return Results.NotFound();
        db.Events.Remove(ev);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
