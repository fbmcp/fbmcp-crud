// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Auth.Database;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api.Leaving;

internal static class LeavingEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder b = api.MapGroup("/houses/{houseId:guid}/bookings/{id:guid}/person").WithTags("Bookings");
        b.MapGet("", CopyGuest).WithName("getGuestCopy");
        b.MapDelete("", EraseGuest).WithName("deleteGuest");
        RouteGroupBuilder t = api.MapGroup("/houses/{houseId:guid}/tenancies/{id:guid}/person").WithTags("Tenancies");
        t.MapGet("", CopyTenant).WithName("getTenantCopy");
        t.MapDelete("", EraseTenant).WithName("deleteTenant");
        api.MapOwnData(HousesOwnData.All, HousesOwnData.OfOthersAsync);
        api.MapKeepingPeriods(sp =>
        {
            KeepingOptions k = sp.GetRequiredService<KeepingOptions>();
            return [new("guests", k.Guests), new("tenants", k.Tenants), new("codeViews", k.CodeViews), new("supportVisits", k.SupportVisits)];
        });
    }

    /// <summary>Everything kept about the guest, in all their stays with this owner.</summary>
    private static async Task<Results<Ok<GuestCopyDto>, NotFound>> CopyGuest(Guid houseId, Guid id, ClaimsPrincipal user, GuestRights guests, CancellationToken ct) =>
        (await guests.CopyAsync(user.Caller(), StayKind.Booking, houseId, id, ct)).Ok();

    /// <summary>Everything kept about the tenant, in all their stays with this owner.</summary>
    private static async Task<Results<Ok<GuestCopyDto>, NotFound>> CopyTenant(Guid houseId, Guid id, ClaimsPrincipal user, GuestRights guests, CancellationToken ct) =>
        (await guests.CopyAsync(user.Caller(), StayKind.Tenancy, houseId, id, ct)).Ok();

    /// <summary>Deletes the guest's details out of all their stays. The nights and the money stay. It cannot be undone.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> EraseGuest(Guid houseId, Guid id, ClaimsPrincipal user, GuestRights guests, CancellationToken ct) =>
        (await guests.EraseAsync(user.Caller(), StayKind.Booking, houseId, id, ct)).NoContent();

    /// <summary>Deletes the tenant's details out of all their stays. The nights and the money stay. It cannot be undone.</summary>
    private static async Task<Results<NoContent, NotFound, Conflict<string>>> EraseTenant(Guid houseId, Guid id, ClaimsPrincipal user, GuestRights guests, CancellationToken ct) =>
        (await guests.EraseAsync(user.Caller(), StayKind.Tenancy, houseId, id, ct)).NoContent();
}
