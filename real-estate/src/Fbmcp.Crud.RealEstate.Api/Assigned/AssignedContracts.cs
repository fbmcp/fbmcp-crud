// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Crud.RealEstate.Data;

namespace Fbmcp.Crud.RealEstate.Api;

// What coordinators and cleaners get. Each answer has only what their role may see, so nothing has to be hidden later.

/// <summary>A house of someone else, and what the user may do there.</summary>
public sealed record AssignedHouseDto(
    Guid Id, string Name, string Address, string Postcode, string? Neighbourhood, string? City, string? Country, HouseRole Role, bool SeesContacts, bool SeesCodes);

/// <param name="LeavesOn">The day to clean.</param>
/// <param name="NextArrival">When the next guest comes; null: nobody is booked.</param>
/// <param name="Urgent">The next guest comes on the same day.</param>
/// <param name="Late">It should have been done on an earlier day.</param>
public sealed record AssignedCleaningDto(
    Guid Id, Guid HouseId, DateOnly ArrivesOn, DateOnly LeavesOn, DateOnly? NextArrival, CleaningState State, bool Urgent, bool Late, DateTimeOffset? DoneAt, bool DoneByYou);

/// <summary>Something is broken or missing. It becomes a task of the owner.</summary>
public sealed record ProblemInput(string Title, string? Notes, bool Urgent);

/// <summary>Someone stays at a house. For coordinators.</summary>
/// <param name="Guest">Null: the booking has no name.</param>
/// <param name="To">Null: a tenancy without an end.</param>
/// <param name="Confirmed">False: the booking is not certain yet.</param>
public sealed record AssignedStayDto(Guid Id, Guid HouseId, StayKind Kind, string? Guest, int? Guests, DateOnly From, DateOnly? To, bool Confirmed);

public sealed record AssignedContactDto(string? Phone, string? Email);

/// <summary>What a code opens. The code itself is a call of its own, which the owner can see.</summary>
public sealed record AssignedCodeDto(Guid Id, Guid HouseId, string Label);

public sealed record CodeTextDto(string Code);

/// <summary>A task without its costs.</summary>
/// <param name="Overdue">Still open and due before today.</param>
public sealed record AssignedTaskDto(
    Guid Id, Guid HouseId, string Title, MaintenanceCategory Category, MaintenancePriority Priority, DateOnly DueDate, MaintenanceStatus Status, string? Vendor,
    DateOnly? CompletedOn, Recurrence Recurrence, string? Notes, bool Overdue, bool AddedByYou);

public sealed record AssignedTaskInput(string Title, MaintenanceCategory Category, MaintenancePriority Priority, DateOnly DueDate, string? Vendor, string? Notes);

public enum NoteAuthor { You, Owner, Someone }

public sealed record AssignedNoteDto(Guid Id, NoteAuthor Author, string Text, DateTimeOffset WrittenAt);

/// <summary>What changed for someone who cleans.</summary>
/// <param name="Before">The day it was before, when it moved.</param>
public sealed record NoticeDto(Guid Id, Guid HouseId, NoticeKind Kind, DateOnly LeavesOn, DateOnly? Before, DateTimeOffset CreatedAt, bool Seen);

/// <param name="UpTo">The latest notice that was on the screen. Later ones stay new.</param>
public sealed record SeenInput(DateTimeOffset UpTo);
