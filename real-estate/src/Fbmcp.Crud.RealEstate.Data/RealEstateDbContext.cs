// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.RealEstate.Data;

/// <summary>
/// The real-estate database. Names are snake_case; enums are stored as their names, so a row reads the same in
/// psql as in the API. Money is <c>numeric(14,2)</c>.
/// </summary>
public sealed class RealEstateDbContext(DbContextOptions<RealEstateDbContext> options) : DbContext(options)
{
    public DbSet<House> Houses => Set<House>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<MaintenanceTask> Maintenance => Set<MaintenanceTask>();
    public DbSet<LedgerEntry> Ledger => Set<LedgerEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<decimal>().HavePrecision(14, 2);
        foreach (Type e in new[]
                 {
                     typeof(PropertyType), typeof(Tenure), typeof(RentalMode), typeof(BookingChannel), typeof(BookingStatus),
                     typeof(MaintenanceCategory), typeof(MaintenancePriority), typeof(MaintenanceStatus), typeof(Recurrence),
                     typeof(LedgerKind), typeof(LedgerCategory),
                 })
        {
            configurationBuilder.Properties(e).HaveConversion<string>().HaveMaxLength(32);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<House>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Address).HasMaxLength(400);
            e.Property(x => x.Postcode).HasMaxLength(16);
            e.Property(x => x.Neighbourhood).HasMaxLength(100);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.Country).HasMaxLength(100);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.HasIndex(x => new { x.OwnerId, x.Archived });
            e.HasMany(x => x.Bookings).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Maintenance).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Ledger).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Booking>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.GuestName).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Ignore(x => x.Nights);
            e.HasIndex(x => new { x.HouseId, x.CheckIn });
            e.ToTable(t => t.HasCheckConstraint("ck_bookings_dates", "check_out > check_in"));
        });

        modelBuilder.Entity<MaintenanceTask>(e =>
        {
            e.ToTable("maintenance_tasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Vendor).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.HasIndex(x => new { x.HouseId, x.Status, x.DueDate });
        });

        modelBuilder.Entity<LedgerEntry>(e =>
        {
            e.ToTable("ledger_entries", t => t.HasCheckConstraint("ck_ledger_entries_amount", "amount >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Description).HasMaxLength(400);
            e.HasIndex(x => new { x.HouseId, x.Date });
            e.HasIndex(x => x.MaintenanceTaskId);
        });
    }
}
