// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of who stays in a house.</summary>
internal static class PeopleEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder b = api.MapGroup("/houses/{houseId:guid}/bookings/{id:guid}").WithTags("Bookings");
        b.MapGet("/contact", BookingContact).WithName("getBookingContact");
        b.MapPost("/same-person", BookingSame).WithName("setBookingSamePerson");
        b.MapPost("/other-person", BookingOther).WithName("setBookingOtherPerson");
        RouteGroupBuilder t = api.MapGroup("/houses/{houseId:guid}/tenancies/{id:guid}").WithTags("Tenancies");
        t.MapGet("/contact", TenancyContact).WithName("getTenancyContact");
        t.MapPost("/same-person", TenancySame).WithName("setTenancySamePerson");
        t.MapPost("/other-person", TenancyOther).WithName("setTenancyOtherPerson");
    }

    private static async Task<Results<Ok<StayContactDto>, NotFound>> BookingContact(
        Guid houseId, Guid id, ClaimsPrincipal user, PeopleService people, CancellationToken ct) => (await people.ContactAsync(user.Caller(), StayKind.Booking, houseId, id, ct)).Ok();

    private static async Task<Results<Ok<StayContactDto>, NotFound>> TenancyContact(
        Guid houseId, Guid id, ClaimsPrincipal user, PeopleService people, CancellationToken ct) => (await people.ContactAsync(user.Caller(), StayKind.Tenancy, houseId, id, ct)).Ok();

    /// <summary>Says that the guest is the same person as the one of another stay. All stays of both are then one person's.</summary>
    private static async Task<Results<Ok<StayContactDto>, NotFound>> BookingSame(
        Guid houseId, Guid id, SamePersonInput body, ClaimsPrincipal user, PeopleService people, CancellationToken ct) =>
        (await people.SameAsync(user.Caller(), StayKind.Booking, houseId, id, body, ct)).Ok();

    /// <summary>Says that the tenant is the same person as the one of another stay. All stays of both are then one person's.</summary>
    private static async Task<Results<Ok<StayContactDto>, NotFound>> TenancySame(
        Guid houseId, Guid id, SamePersonInput body, ClaimsPrincipal user, PeopleService people, CancellationToken ct) =>
        (await people.SameAsync(user.Caller(), StayKind.Tenancy, houseId, id, body, ct)).Ok();

    /// <summary>Says that the guest is not the person of the other stays: this booking becomes someone else's.</summary>
    private static async Task<Results<Ok<StayContactDto>, NotFound>> BookingOther(
        Guid houseId, Guid id, ClaimsPrincipal user, PeopleService people, CancellationToken ct) =>
        (await people.OtherAsync(user.Caller(), StayKind.Booking, houseId, id, ct)).Ok();

    /// <summary>Says that the tenant is not the person of the other stays: this tenancy becomes someone else's.</summary>
    private static async Task<Results<Ok<StayContactDto>, NotFound>> TenancyOther(
        Guid houseId, Guid id, ClaimsPrincipal user, PeopleService people, CancellationToken ct) =>
        (await people.OtherAsync(user.Caller(), StayKind.Tenancy, houseId, id, ct)).Ok();
}
