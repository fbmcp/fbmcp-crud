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
    public DbSet<Tenancy> Tenancies => Set<Tenancy>();
    public DbSet<NightPrice> Prices => Set<NightPrice>();
    public DbSet<MaintenanceTask> Maintenance => Set<MaintenanceTask>();
    public DbSet<LedgerEntry> Ledger => Set<LedgerEntry>();
    public DbSet<ChannelLink> Channels => Set<ChannelLink>();
    public DbSet<ChannelChange> ChannelChanges => Set<ChannelChange>();
    public DbSet<ChannelOwner> ChannelOwners => Set<ChannelOwner>();
    public DbSet<ChannelAccount> ChannelAccounts => Set<ChannelAccount>();
    public DbSet<ChannelRequest> ChannelRequests => Set<ChannelRequest>();
    public DbSet<ChannelProgress> ChannelProgress => Set<ChannelProgress>();
    public DbSet<ChannelBudget> ChannelBudgets => Set<ChannelBudget>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<ReviewMention> ReviewMentions => Set<ReviewMention>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<decimal>().HavePrecision(14, 2);
        foreach (Type e in new[]
                 {
                     typeof(PropertyType), typeof(SizeUnit), typeof(Tenure), typeof(RentalMode), typeof(BookingChannel), typeof(BookingStatus),
                     typeof(MaintenanceCategory), typeof(MaintenancePriority), typeof(MaintenanceStatus), typeof(Recurrence),
                     typeof(LedgerKind), typeof(LedgerCategory), typeof(ChannelLinkState), typeof(ChannelChangeKind),
                     typeof(ChannelRequestKind), typeof(ReplyState),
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
            e.Property(x => x.PlaceId).HasMaxLength(100);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Neighbourhood).HasMaxLength(100);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.Country).HasMaxLength(100);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.ContactEmail).HasMaxLength(254);
            e.Property(x => x.ContactPhone).HasMaxLength(40);
            e.HasIndex(x => new { x.OwnerId, x.Archived });
            e.HasMany(x => x.Tenancies).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Prices).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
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
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.RevisionId).HasMaxLength(64);
            e.Property(x => x.Source).HasMaxLength(100);
            e.Property(x => x.ReservationCode).HasMaxLength(100);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.PlatformNotes).HasMaxLength(4000);
            e.Property(x => x.GuestEmail).HasMaxLength(254);
            e.Property(x => x.GuestPhone).HasMaxLength(64);
            e.HasIndex(x => new { x.HouseId, x.CheckIn });
            e.HasIndex(x => x.ExternalId).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_bookings_dates", "check_out > check_in"));
        });

        modelBuilder.Entity<Tenancy>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.TenantName).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.HasIndex(x => new { x.HouseId, x.StartsOn });
            e.ToTable(t => t.HasCheckConstraint("ck_tenancies_dates", "ends_on > starts_on"));
        });

        modelBuilder.Entity<NightPrice>(e =>
        {
            e.ToTable("night_prices");
            e.HasKey(x => new { x.HouseId, x.Night });
        });

        modelBuilder.Entity<MaintenanceTask>(e =>
        {
            e.ToTable("maintenance_tasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Vendor).HasMaxLength(200);
            e.Property(x => x.ReviewTopic).HasMaxLength(40);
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
            // A month's rent is paid once.
            e.HasIndex(x => new { x.TenancyId, x.RentMonth }).IsUnique();
            e.HasOne<Tenancy>().WithMany().HasForeignKey(x => x.TenancyId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ChannelLink>(e =>
        {
            e.ToTable("channel_links");
            e.HasKey(x => x.HouseId);
            e.HasOne(x => x.House).WithOne().HasForeignKey<ChannelLink>(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.PropertyId).HasMaxLength(64);
            e.Property(x => x.RoomTypeId).HasMaxLength(64);
            e.Property(x => x.RatePlanId).HasMaxLength(64);
            e.Property(x => x.SendError).HasMaxLength(500);
            e.Property(x => x.ReceiveError).HasMaxLength(500);
            e.HasIndex(x => x.PropertyId).IsUnique();
            e.HasIndex(x => x.NextFullAt);
            e.HasIndex(x => x.BookingsAskedAt).HasFilter("bookings_asked_at IS NOT NULL");
            e.HasIndex(x => x.AccountsNextAt).HasFilter("accounts_next_at IS NOT NULL");
        });

        modelBuilder.Entity<ChannelProgress>(e =>
        {
            e.ToTable("channel_progress");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new ChannelProgress());
        });

        modelBuilder.Entity<ChannelBudget>(e =>
        {
            e.ToTable("channel_budgets");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(32);
        });

        modelBuilder.Entity<ChannelChange>(e =>
        {
            e.ToTable("channel_changes", t => t.HasCheckConstraint("ck_channel_changes_nights", "\"to\" > \"from\""));
            e.HasKey(x => x.Id);
            e.HasOne(x => x.House).WithMany().HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.HouseId, x.Kind });
            e.HasIndex(x => new { x.Routine, x.Kind, x.Id });
        });

        modelBuilder.Entity<ChannelOwner>(e =>
        {
            e.ToTable("channel_owners");
            e.HasKey(x => x.OwnerId);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.GroupId).HasMaxLength(64);
        });

        modelBuilder.Entity<ChannelAccount>(e =>
        {
            e.ToTable("channel_accounts");
            e.HasKey(x => new { x.HouseId, x.ExternalId });
            e.HasOne(x => x.House).WithMany().HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.Platform).HasMaxLength(100);
            e.Property(x => x.Error).HasMaxLength(500);
        });

        modelBuilder.Entity<ChannelRequest>(e =>
        {
            e.ToTable("channel_requests");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.House).WithMany().HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.GuestName).HasMaxLength(200);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.BookingId).HasMaxLength(64);
        });

        modelBuilder.Entity<Review>(e =>
        {
            e.ToTable("reviews");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.House).WithMany().HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Mentions).WithOne(x => x.Review).HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Platform).HasMaxLength(100);
            e.Property(x => x.GuestName).HasMaxLength(200);
            e.Property(x => x.Score).HasPrecision(4, 2);
            e.Property(x => x.Scores).HasColumnType("jsonb");
            e.Property(x => x.Language).HasMaxLength(2);
            e.Property(x => x.ReplyBy).HasMaxLength(200);
            e.Property(x => x.ReplyError).HasMaxLength(500);
            e.HasIndex(x => new { x.HouseId, x.WrittenAt });
            // What waits for the model: few rows, however many reviews there are.
            e.HasIndex(x => x.WrittenAt).HasDatabaseName("ix_reviews_to_sort").HasFilter("sorted_at IS NULL AND text IS NOT NULL");
            e.HasIndex(x => x.ReplyState).HasDatabaseName("ix_reviews_to_answer").HasFilter("reply_state = 'Ready' OR (reply_state = 'None' AND NOT replied AND text IS NOT NULL)");
        });

        modelBuilder.Entity<ReviewMention>(e =>
        {
            e.ToTable("review_mentions");
            e.HasKey(x => new { x.ReviewId, x.Topic, x.Good });
            e.Property(x => x.Topic).HasMaxLength(40);
        });
    }
}
