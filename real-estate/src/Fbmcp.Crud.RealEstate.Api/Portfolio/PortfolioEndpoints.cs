// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes that read all of a user's houses at once.</summary>
internal static class PortfolioEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/maintenance", Tasks).WithTags("Maintenance").WithName("listAllMaintenance");
        api.MapGet("/tenancies", Tenancies).WithTags("Tenancies").WithName("listAllTenancies");
        api.MapGet("/people", People).WithTags("Summary").WithName("listPeople");
        api.MapGet("/ledger", Ledger).WithTags("Ledger").WithName("listAllLedger");
        api.MapGet("/money", Money).WithTags("Summary").WithName("getMoney");
    }

    /// <summary>The open tasks, the first due first.</summary>
    /// <param name="doneSince">Also the tasks that were done on or after this day.</param>
    private static async Task<Ok<List<MaintenanceDto>>> Tasks(DateOnly? doneSince, ClaimsPrincipal user, PortfolioService portfolio, CancellationToken ct) =>
        TypedResults.Ok(await portfolio.TasksAsync(user.Caller(), doneSince, ct));

    /// <summary>Every tenancy with its rents, the latest first.</summary>
    private static async Task<Ok<List<TenancyDto>>> Tenancies(ClaimsPrincipal user, PortfolioService portfolio, CancellationToken ct) =>
        TypedResults.Ok(await portfolio.TenanciesAsync(user.Caller(), ct));

    /// <summary>
    /// Every guest and tenant with their stay, the latest first: what a search by name needs. It takes no name, so none
    /// is ever in an address or a log.
    /// </summary>
    private static async Task<Ok<List<PersonDto>>> People(ClaimsPrincipal user, PortfolioService portfolio, CancellationToken ct) =>
        TypedResults.Ok(await portfolio.PeopleAsync(user.Caller(), ct));

    /// <summary>The ledger of a period of at most 366 days, the newest first. Bookings are not in it.</summary>
    /// <param name="from">From this day, included.</param>
    /// <param name="to">Before this day.</param>
    private static async Task<Results<Ok<List<LedgerDto>>, ValidationProblem>> Ledger(
        DateOnly from, DateOnly to, ClaimsPrincipal user, PortfolioService portfolio, CancellationToken ct) =>
        (await portfolio.LedgerAsync(user.Caller(), from, to, ct)).Ok();

    /// <summary>
    /// The money of a period of at most 366 days, once per currency, the one of most houses first. It is counted as in
    /// the summary: a booking's net amount by its nights, everything else on its day in the ledger.
    /// </summary>
    /// <param name="from">From this day, included.</param>
    /// <param name="to">Before this day.</param>
    private static async Task<Results<Ok<List<CurrencyMoney>>, ValidationProblem>> Money(
        DateOnly from, DateOnly to, ClaimsPrincipal user, PortfolioService portfolio, CancellationToken ct) =>
        (await portfolio.MoneyAsync(user.Caller(), from, to, ct)).Ok();
}
