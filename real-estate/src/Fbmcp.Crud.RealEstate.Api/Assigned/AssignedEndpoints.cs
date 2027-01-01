// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Claims;
using Fbmcp.Crud.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Fbmcp.Crud.RealEstate.Api;

/// <summary>The routes of whoever helps at the houses of someone else.</summary>
internal static class AssignedEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder g = api.MapGroup("/assigned").WithTags("Assigned");
        g.MapGet("/houses", Houses).WithName("listAssignedHouses");
        g.MapGet("/cleanings", Cleanings).WithName("listAssignedCleanings");
        g.MapPut("/cleanings/{id:guid}/done", SetCleaningDone).WithName("setAssignedCleaningDone");
        g.MapPost("/houses/{houseId:guid}/problems", Report).WithName("reportProblem");
        g.MapGet("/notices", Notices).WithName("listNotices");
        g.MapPost("/notices/seen", Seen).WithName("markNoticesSeen");
        g.MapGet("/stays", Stays).WithName("listAssignedStays");
        g.MapGet("/stays/{id:guid}/contact", Contact).WithName("getAssignedContact");
        g.MapGet("/codes", Codes).WithName("listAssignedCodes");
        g.MapPost("/codes/{id:guid}/view", ViewCode).WithName("viewAssignedCode");
        g.MapGet("/tasks", Tasks).WithName("listAssignedTasks");
        g.MapPost("/houses/{houseId:guid}/tasks", AddTask).WithName("addAssignedTask");
        g.MapPost("/tasks/{id:guid}/done", FinishTask).WithName("finishAssignedTask");
        g.MapGet("/tasks/{id:guid}/notes", Notes).WithName("listAssignedTaskNotes");
        g.MapPost("/tasks/{id:guid}/notes", AddNote).WithName("addAssignedTaskNote");
    }

    /// <summary>The houses of others that the user helps with. Empty for everyone else.</summary>
    private static async Task<Ok<List<AssignedHouseDto>>> Houses(ClaimsPrincipal user, AssignedHouseService houses, CancellationToken ct) =>
        TypedResults.Ok(await houses.ListAsync(user.Caller(), ct));

    /// <summary>The cleanings of a period.</summary>
    /// <param name="from">The first day.</param>
    /// <param name="to">The day after the last; at most 100 days later.</param>
    private static async Task<Results<Ok<List<AssignedCleaningDto>>, ValidationProblem>> Cleanings(
        DateOnly from, DateOnly to, ClaimsPrincipal user, AssignedCleaningService cleanings, CancellationToken ct) =>
        (await cleanings.ListAsync(user.Caller(), from, to, ct)).Ok();

    private static async Task<Results<Ok<AssignedCleaningDto>, NotFound, Conflict<string>>> SetCleaningDone(
        Guid id, DoneInput body, ClaimsPrincipal user, AssignedCleaningService cleanings, CancellationToken ct) =>
        (await cleanings.SetDoneAsync(user.Caller(), id, body, ct)).Ok();

    private static async Task<Results<NoContent, ValidationProblem, NotFound>> Report(
        Guid houseId, ProblemInput body, ClaimsPrincipal user, AssignedTaskService tasks, CancellationToken ct) =>
        (await tasks.ReportAsync(user.Caller(), houseId, body, ct)).NoContent();

    /// <summary>The latest 100 changes of the cleanings, the newest first.</summary>
    private static async Task<Ok<List<NoticeDto>>> Notices(ClaimsPrincipal user, AssignedCleaningService cleanings, CancellationToken ct) =>
        TypedResults.Ok(await cleanings.NoticesAsync(user.Caller(), ct));

    private static async Task<Results<NoContent, NotFound>> Seen(SeenInput body, ClaimsPrincipal user, AssignedCleaningService cleanings, CancellationToken ct) =>
        (await cleanings.SeenAsync(user.Caller(), body, ct)).NoContent();

    /// <summary>Who stays in a period. Coordinators only.</summary>
    /// <param name="from">The first day.</param>
    /// <param name="to">The day after the last; at most 100 days later.</param>
    private static async Task<Results<Ok<List<AssignedStayDto>>, ValidationProblem>> Stays(
        DateOnly from, DateOnly to, ClaimsPrincipal user, AssignedHouseService houses, CancellationToken ct) =>
        (await houses.StaysAsync(user.Caller(), from, to, ct)).Ok();

    /// <summary>How to reach whoever stays, for coordinators whom the owner allows it.</summary>
    private static async Task<Results<Ok<AssignedContactDto>, NotFound>> Contact(Guid id, ClaimsPrincipal user, AssignedHouseService houses, CancellationToken ct) =>
        (await houses.ContactAsync(user.Caller(), id, ct)).Ok();

    /// <summary>What there are codes for, for whom the owner allows them.</summary>
    private static async Task<Ok<List<AssignedCodeDto>>> Codes(ClaimsPrincipal user, AssignedHouseService houses, CancellationToken ct) =>
        TypedResults.Ok(await houses.CodesAsync(user.Caller(), ct));

    /// <summary>One code. The owner sees who looked at it and when.</summary>
    private static async Task<Results<Ok<CodeTextDto>, NotFound>> ViewCode(Guid id, ClaimsPrincipal user, AssignedHouseService houses, CancellationToken ct) =>
        (await houses.ViewCodeAsync(user.Caller(), id, ct)).Ok();

    /// <summary>The tasks of all coordinated houses: the open ones, the first due first, then the others, the latest first.</summary>
    /// <param name="open">True: only planned and in-progress tasks.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 500; absent: 100.</param>
    private static async Task<Results<Ok<PageOf<AssignedTaskDto>>, ValidationProblem>> Tasks(
        bool? open, int? page, int? pageSize, ClaimsPrincipal user, AssignedTaskService tasks, CancellationToken ct) =>
        (await tasks.ListAsync(user.Caller(), open, page, pageSize, ct)).Ok();

    private static async Task<Results<Ok<AssignedTaskDto>, ValidationProblem, NotFound>> AddTask(
        Guid houseId, AssignedTaskInput body, ClaimsPrincipal user, AssignedTaskService tasks, CancellationToken ct) =>
        (await tasks.AddAsync(user.Caller(), houseId, body, ct)).Ok();

    private static async Task<Results<NoContent, NotFound, Conflict<string>>> FinishTask(Guid id, ClaimsPrincipal user, AssignedTaskService tasks, CancellationToken ct) =>
        (await tasks.FinishAsync(user.Caller(), id, ct)).NoContent();

    private static async Task<Results<Ok<List<AssignedNoteDto>>, NotFound>> Notes(Guid id, ClaimsPrincipal user, AssignedTaskService tasks, CancellationToken ct) =>
        (await tasks.NotesAsync(user.Caller(), id, ct)).Ok();

    private static async Task<Results<Ok<AssignedNoteDto>, ValidationProblem, NotFound, Conflict<string>>> AddNote(
        Guid id, TaskNoteInput body, ClaimsPrincipal user, AssignedTaskService tasks, CancellationToken ct) =>
        (await tasks.AddNoteAsync(user.Caller(), id, body, ct)).Ok();
}
