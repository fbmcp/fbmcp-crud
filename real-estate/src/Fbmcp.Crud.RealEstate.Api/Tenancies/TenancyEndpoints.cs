// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of a house's tenancies.</summary>
internal static class TenancyEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/tenancies").WithTags("Tenancies");
        g.MapGet("", List).WithName("listTenancies");
        g.MapPost("", Create).WithName("createTenancy");
        g.MapPut("/{id:guid}", Update).WithName("updateTenancy");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteTenancy");
        g.MapPost("/{id:guid}/rents", PayRent).WithName("payRent");
    }

    /// <summary>The latest first.</summary>
    private static async Task<Results<Ok<List<TenancyDto>>, NotFound>> List(
        Guid houseId, ClaimsPrincipal user, TenancyService tenancies, CancellationToken ct) =>
        (await tenancies.ListAsync(user.Caller(), houseId, ct)).Ok();

    private static async Task<Results<Created<TenancyDto>, ValidationProblem, NotFound, Conflict<string>>> Create(
        Guid houseId, TenancyInput body, ClaimsPrincipal user, TenancyService tenancies, CancellationToken ct) =>
        (await tenancies.CreateAsync(user.Caller(), houseId, body, ct)).Created(t => $"/api/v1/houses/{houseId}/tenancies/{t.Id}");

    private static async Task<Results<Ok<TenancyDto>, ValidationProblem, NotFound, Conflict<string>>> Update(
        Guid houseId, Guid id, TenancyInput body, ClaimsPrincipal user, TenancyService tenancies, CancellationToken ct) =>
        (await tenancies.UpdateAsync(user.Caller(), houseId, id, body, ct)).Ok();

    /// <summary>Deletes the tenancy. The rent that was paid stays in the ledger: the money came in.</summary>
    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, TenancyService tenancies, CancellationToken ct) =>
        (await tenancies.DeleteAsync(user.Caller(), houseId, id, ct)).NoContent();

    /// <summary>Marks one month's rent as paid: writes its income entry in the ledger.</summary>
    private static async Task<Results<Ok<TenancyDto>, ValidationProblem, NotFound, Conflict<string>>> PayRent(
        Guid houseId, Guid id, RentPaidInput body, ClaimsPrincipal user, TenancyService tenancies, CancellationToken ct) =>
        (await tenancies.PayRentAsync(user.Caller(), houseId, id, body, ct)).Ok();
}
