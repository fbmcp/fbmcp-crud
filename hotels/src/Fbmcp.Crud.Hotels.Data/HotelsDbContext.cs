// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Hotels.Data;

/// <summary>
/// The hotels reference database: properties/inventory, monthly budgets/targets, and calendar/comp-set events.
/// Names are snake_case via UseSnakeCaseNamingConvention.
/// </summary>
public sealed class HotelsDbContext(DbContextOptions<HotelsDbContext> options) : DbContext(options)
{
    public DbSet<HotelProperty> Properties => Set<HotelProperty>();
    public DbSet<HotelBudget> Budgets => Set<HotelBudget>();
    public DbSet<HotelCalendarEvent> Events => Set<HotelCalendarEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<HotelProperty>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(128).IsRequired();
            e.Property(x => x.Code).HasMaxLength(64).IsRequired();
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(8).IsRequired();
            e.HasIndex(x => new { x.OwnerId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<HotelBudget>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Month).HasMaxLength(7).IsRequired();
            e.HasIndex(x => new { x.PropertyId, x.Month }).IsUnique();
            e.HasOne(x => x.Property)
                .WithMany(p => p.Budgets)
                .HasForeignKey(x => x.PropertyId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HotelCalendarEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(160).IsRequired();
            e.Property(x => x.Category).HasMaxLength(48).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.HasIndex(x => new { x.PropertyId, x.StartDate });
            e.HasOne(x => x.Property)
                .WithMany(p => p.Events)
                .HasForeignKey(x => x.PropertyId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
