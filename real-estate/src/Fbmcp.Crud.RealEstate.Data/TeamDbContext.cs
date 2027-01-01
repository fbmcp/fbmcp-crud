// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// The real-estate database as coordinators and cleaners see it. Its records have only the columns that the database gives
/// to their account, so no money, no platform and no guest's contact can be asked for here. The tables and columns are
/// those of <see cref="RealEstateDbContext"/>, which also makes them.
/// </summary>
public sealed class TeamDbContext(DbContextOptions<TeamDbContext> options) : DbContext(options), ITeamDatabase
{
    public DbSet<TeamHouse> Houses => Set<TeamHouse>();
    public DbSet<TeamMember> Members => Set<TeamMember>();
    public DbSet<TeamBooking> Bookings => Set<TeamBooking>();
    public DbSet<TeamTenancy> Tenancies => Set<TeamTenancy>();
    public DbSet<TeamTask> Tasks => Set<TeamTask>();
    public DbSet<TeamTaskNote> TaskNotes => Set<TeamTaskNote>();
    public DbSet<TeamCode> Codes => Set<TeamCode>();
    public DbSet<TeamCleaning> Cleanings => Set<TeamCleaning>();
    public DbSet<TeamNotice> Notices => Set<TeamNotice>();
    public DbSet<TeamCodeView> CodeViews => Set<TeamCodeView>();
    public DbSet<TeamCoOwner> CoOwners => Set<TeamCoOwner>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.UseSealed();
        foreach (Type e in new[]
                 {
                     typeof(HouseRole), typeof(BookingStatus), typeof(MaintenanceCategory), typeof(MaintenancePriority), typeof(MaintenanceStatus),
                     typeof(Recurrence), typeof(CleaningState), typeof(NoticeKind),
                 })
        {
            configurationBuilder.Properties(e).HaveConversion<string>().HaveMaxLength(32);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.AddOwnerKeys();
        // The setup step alone uses it.
        modelBuilder.Entity<OwnerKeyMark>().Ignore("CreatedAt");
        modelBuilder.Entity<TeamHouse>().ToTable("houses");
        modelBuilder.Entity<TeamMember>(e =>
        {
            e.ToTable("house_members");
            e.HasKey(x => new { x.HouseId, x.UserId });
        });
        modelBuilder.Entity<TeamBooking>().ToTable("bookings");
        modelBuilder.Entity<TeamTenancy>().ToTable("tenancies");
        modelBuilder.Entity<TeamTask>().ToTable("maintenance_tasks");
        modelBuilder.Entity<TeamTaskNote>().ToTable("task_notes");
        modelBuilder.Entity<TeamCode>().ToTable("house_codes");
        modelBuilder.Entity<TeamCleaning>().ToTable("cleanings");
        modelBuilder.Entity<TeamNotice>().ToTable("notices");
        modelBuilder.Entity<TeamCodeView>().ToTable("code_views");
        modelBuilder.Entity<TeamCoOwner>(e =>
        {
            e.ToTable("co_owners");
            e.HasKey(x => new { x.OwnerId, x.UserId });
        });
        foreach (Microsoft.EntityFrameworkCore.Metadata.IMutableProperty id in modelBuilder.Model.GetEntityTypes().Select(t => t.FindProperty("Id")).OfType<Microsoft.EntityFrameworkCore.Metadata.IMutableProperty>())
        {
            id.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
        }
    }
}

public sealed class TeamHouse : IOwned
{
    public Guid Id { get; set; }
    public string OwnerId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Postcode { get; set; } = "";
    public string? Neighbourhood { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? TimeZone { get; set; }
    public bool Archived { get; set; }
}

/// <summary>What the signed-in user may do with a house. They see no other member.</summary>
public sealed class TeamMember : IOwned
{
    public Guid HouseId { get; set; }
    public string OwnerId { get; set; } = "";
    public string UserId { get; set; } = "";
    public HouseRole Role { get; set; }
    public bool SeesContacts { get; set; }
    public bool SeesCodes { get; set; }
}

public sealed class TeamBooking : IOwned
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string OwnerId { get; set; } = "";
    public Sealed? GuestName { get; set; }
    public DateOnly CheckIn { get; set; }
    public DateOnly CheckOut { get; set; }
    public int? Guests { get; set; }
    public BookingStatus Status { get; set; }
}

public sealed class TeamTenancy : IOwned
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string OwnerId { get; set; } = "";
    public Sealed? TenantName { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
}

/// <summary>A task without what it costs.</summary>
public sealed class TeamTask : IOwned
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string OwnerId { get; set; } = "";
    public Sealed Title { get; set; } = "";
    public MaintenanceCategory Category { get; set; }
    public MaintenancePriority Priority { get; set; }
    public DateOnly DueDate { get; set; }
    public MaintenanceStatus Status { get; set; }
    public Sealed? Vendor { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public Recurrence Recurrence { get; set; }
    public Sealed? Notes { get; set; }
    public string? CreatedBy { get; set; }
    public bool FollowUp { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class TeamTaskNote : IOwned
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string OwnerId { get; set; } = "";
    public Guid TaskId { get; set; }
    public string AuthorId { get; set; } = "";
    public Sealed Text { get; set; } = "";
    public DateTimeOffset WrittenAt { get; set; }
}

/// <summary>What a code opens. The code itself comes only from the function that notes who asked for it.</summary>
public sealed class TeamCode : IOwned
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string OwnerId { get; set; } = "";
    public Sealed Label { get; set; } = "";
}

public sealed class TeamCleaning
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public DateOnly ArrivesOn { get; set; }
    public DateOnly LeavesOn { get; set; }
    public DateOnly? NextArrival { get; set; }
    public CleaningState State { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public string? DoneBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class TeamNotice
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string UserId { get; set; } = "";
    public NoticeKind Kind { get; set; }
    public DateOnly LeavesOn { get; set; }
    public DateOnly? Before { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
}

/// <summary>One of several people who own the houses together, to tell their remarks from those of a helper.</summary>
public sealed class TeamCoOwner : IOwned
{
    public string OwnerId { get; set; } = "";
    public string UserId { get; set; } = "";
}

/// <summary>That the signed-in user looked at a code.</summary>
public sealed class TeamCodeView
{
    public Guid Id { get; set; }
    public Guid HouseId { get; set; }
    public string UserId { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
