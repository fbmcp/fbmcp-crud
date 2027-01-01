// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of a house's tasks.</summary>
internal static class MaintenanceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/houses/{houseId:guid}/maintenance").WithTags("Maintenance");
        g.MapGet("", List).WithName("listMaintenance");
        g.MapPost("", Create).WithName("createMaintenance");
        g.MapPut("/{id:guid}", Update).WithName("updateMaintenance");
        g.MapDelete("/{id:guid}", Delete).WithName("deleteMaintenance");
        g.MapGet("/{id:guid}/notes", Notes).WithName("listTaskNotes");
        g.MapPost("/{id:guid}/notes", AddNote).WithName("addTaskNote");
    }

    /// <summary>A house's tasks: the open ones, the first due first, then the others, the latest first.</summary>
    /// <param name="open">True: only planned and in-progress tasks.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<MaintenanceDto>>, ValidationProblem, NotFound>> List(
        Guid houseId, bool? open, int? page, int? pageSize, ClaimsPrincipal user, MaintenanceService maintenance, CancellationToken ct) =>
        (await maintenance.ListAsync(user.Caller(), houseId, open, page, pageSize, ct)).Ok();

    private static async Task<Results<Created<MaintenanceSaved>, ValidationProblem, NotFound>> Create(
        Guid houseId, MaintenanceInput body, ClaimsPrincipal user, MaintenanceService maintenance, CancellationToken ct) =>
        (await maintenance.CreateAsync(user.Caller(), houseId, body, ct)).Created(s => $"/api/v1/houses/{houseId}/maintenance/{s.Task.Id}");

    private static async Task<Results<Ok<MaintenanceSaved>, ValidationProblem, NotFound>> Update(
        Guid houseId, Guid id, MaintenanceInput body, ClaimsPrincipal user, MaintenanceService maintenance, CancellationToken ct) =>
        (await maintenance.UpdateAsync(user.Caller(), houseId, id, body, ct)).Ok();

    /// <summary>What the owner and the coordinators wrote about a task, the first one first.</summary>
    private static async Task<Results<Ok<List<TaskNoteDto>>, NotFound>> Notes(
        Guid houseId, Guid id, ClaimsPrincipal user, MaintenanceService maintenance, CancellationToken ct) =>
        (await maintenance.NotesAsync(user.Caller(), houseId, id, ct)).Ok();

    private static async Task<Results<Ok<TaskNoteDto>, ValidationProblem, NotFound, Conflict<string>>> AddNote(
        Guid houseId, Guid id, TaskNoteInput body, ClaimsPrincipal user, MaintenanceService maintenance, CancellationToken ct) =>
        (await maintenance.AddNoteAsync(user.Caller(), houseId, id, body, ct)).Ok();

    /// <summary>Deletes the task and the ledger expense it wrote.</summary>
    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid houseId, Guid id, ClaimsPrincipal user, MaintenanceService maintenance, CancellationToken ct) =>
        (await maintenance.DeleteAsync(user.Caller(), houseId, id, ct)).NoContent();
}
