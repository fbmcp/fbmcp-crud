// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of a house's bookings.</summary>
internal static class BookingEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/bookings").WithTags("Bookings");
        g.MapGet("", List).WithName("listBookings");
        g.MapPost("", Create).WithName("createBooking");
        g.MapPut("/{id:guid}", Update).WithName("updateBooking");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteBooking");
    }

    /// <summary>A house's bookings, the latest stay first.</summary>
    /// <param name="from">Only stays that end after this day.</param>
    /// <param name="to">Only stays that start before this day.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<BookingDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, DateOnly? from, DateOnly? to, int? page, int? pageSize, ClaimsPrincipal user, BookingService bookings, CancellationToken ct) =>
        (await bookings.ListAsync(user.Caller(), houseId, from, to, page, pageSize, ct)).Ok();

    private static async Task<Results<Created<BookingDto>, ValidationProblem, NotFound, Conflict<string>>> Create(
        Guid houseId, BookingInput body, ClaimsPrincipal user, BookingService bookings, CancellationToken ct) =>
        (await bookings.CreateAsync(user.Caller(), houseId, body, ct)).Created(b => $"/api/v1/houses/{houseId}/bookings/{b.Id}");

    /// <summary>Replaces the booking. Of a platform's booking (one with a <c>source</c>) only the notes are replaced.</summary>
    private static async Task<Results<Ok<BookingDto>, ValidationProblem, NotFound, Conflict<string>>> Update(
        Guid houseId, Guid id, BookingInput body, ClaimsPrincipal user, BookingService bookings, CancellationToken ct) =>
        (await bookings.UpdateAsync(user.Caller(), houseId, id, body, ct)).Ok();

    /// <summary>Deletes a booking that was entered here. A platform's booking is cancelled there: 409.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, BookingService bookings, CancellationToken ct) =>
        (await bookings.DeleteAsync(user.Caller(), houseId, id, ct)).NoContent();
}
