// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of a house's income and costs.</summary>
internal static class LedgerEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/ledger").WithTags("Ledger");
        g.MapGet("", List).WithName("listLedger");
        g.MapPost("", Create).WithName("createLedgerEntry");
        g.MapPut("/{id:guid}", Update).WithName("updateLedgerEntry");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteLedgerEntry");
    }

    /// <summary>A house's income and costs, the newest first. Bookings are not in it.</summary>
    /// <param name="from">From this day, included.</param>
    /// <param name="to">Before this day.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<LedgerDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, DateOnly? from, DateOnly? to, int? page, int? pageSize, ClaimsPrincipal user, LedgerService ledger, CancellationToken ct) =>
        (await ledger.ListAsync(user.Caller(), houseId, from, to, page, pageSize, ct)).Ok();

    private static async Task<Results<Created<LedgerDto>, ValidationProblem, NotFound>> Create(
        Guid houseId, LedgerInput body, ClaimsPrincipal user, LedgerService ledger, CancellationToken ct) =>
        (await ledger.CreateAsync(user.Caller(), houseId, body, ct)).Created(e => $"/api/v1/houses/{houseId}/ledger/{e.Id}");

    private static async Task<Results<Ok<LedgerDto>, ValidationProblem, NotFound>> Update(
        Guid houseId, Guid id, LedgerInput body, ClaimsPrincipal user, LedgerService ledger, CancellationToken ct) =>
        (await ledger.UpdateAsync(user.Caller(), houseId, id, body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound>> Delete(Guid houseId, Guid id, ClaimsPrincipal user, LedgerService ledger, CancellationToken ct) =>
        (await ledger.DeleteAsync(user.Caller(), houseId, id, ct)).NoContent();
}
