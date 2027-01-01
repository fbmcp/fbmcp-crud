// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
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
    public DbSet<Person> People => Set<Person>();
    public DbSet<PersonMark> PersonMarks => Set<PersonMark>();
    public DbSet<NightPrice> Prices => Set<NightPrice>();
    public DbSet<MaintenanceTask> Maintenance => Set<MaintenanceTask>();
    public DbSet<LedgerEntry> Ledger => Set<LedgerEntry>();
    public DbSet<HouseFact> Facts => Set<HouseFact>();
    public DbSet<ChannelLink> Channels => Set<ChannelLink>();
    public DbSet<ChannelChange> ChannelChanges => Set<ChannelChange>();
    public DbSet<ChannelOwner> ChannelOwners => Set<ChannelOwner>();
    public DbSet<ChannelLeftover> ChannelLeftovers => Set<ChannelLeftover>();
    public DbSet<ChannelAccount> ChannelAccounts => Set<ChannelAccount>();
    public DbSet<ChannelRequest> ChannelRequests => Set<ChannelRequest>();
    public DbSet<ChannelProgress> ChannelProgress => Set<ChannelProgress>();
    public DbSet<ChannelBudget> ChannelBudgets => Set<ChannelBudget>();
    public DbSet<MessageThread> MessageThreads => Set<MessageThread>();
    public DbSet<AiChoice> AiChoices => Set<AiChoice>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<ReviewMention> ReviewMentions => Set<ReviewMention>();
    public DbSet<TeamPerson> TeamPeople => Set<TeamPerson>();
    public DbSet<HouseMember> Members => Set<HouseMember>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<InvitationHouse> InvitationHouses => Set<InvitationHouse>();
    public DbSet<HouseCode> Codes => Set<HouseCode>();
    public DbSet<CodeView> CodeViews => Set<CodeView>();
    public DbSet<Cleaning> Cleanings => Set<Cleaning>();
    public DbSet<Notice> Notices => Set<Notice>();
    public DbSet<CleaningWish> CleaningWishes => Set<CleaningWish>();
    public DbSet<TaskNote> TaskNotes => Set<TaskNote>();
    public DbSet<CoOwner> CoOwners => Set<CoOwner>();
    public DbSet<EndedOwner> EndedOwners => Set<EndedOwner>();
    public DbSet<SupportVisit> SupportVisits => Set<SupportVisit>();
    public DbSet<SupportVisitHouse> SupportVisitHouses => Set<SupportVisitHouse>();
    public DbSet<SupportLook> SupportLooks => Set<SupportLook>();

    /// <summary>The records of a house. Each row also holds the house's owner, whom the database fills in itself.</summary>
    private static readonly Type[] OfHouses =
    [
        typeof(Booking), typeof(Tenancy), typeof(NightPrice), typeof(MaintenanceTask), typeof(LedgerEntry), typeof(HouseFact), typeof(ChannelLink),
        typeof(ChannelChange), typeof(ChannelAccount), typeof(ChannelRequest), typeof(Review), typeof(ReviewMention), typeof(MessageThread),
        typeof(HouseMember), typeof(InvitationHouse), typeof(HouseCode), typeof(CodeView), typeof(Cleaning), typeof(Notice), typeof(CleaningWish), typeof(TaskNote),
        typeof(SupportVisitHouse), typeof(SupportLook),
    ];

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.UseSealed();
        configurationBuilder.Properties<decimal>().HavePrecision(14, 2);
        foreach (Type e in new[]
                 {
                     typeof(PropertyType), typeof(SizeUnit), typeof(Tenure), typeof(RentalMode), typeof(BookingChannel), typeof(BookingStatus),
                     typeof(MaintenanceCategory), typeof(MaintenancePriority), typeof(MaintenanceStatus), typeof(Recurrence),
                     typeof(LedgerKind), typeof(LedgerCategory), typeof(ChannelLinkState), typeof(ChannelChangeKind),
                     typeof(ChannelRequestKind), typeof(LeftoverKind), typeof(ReplyState), typeof(FactAudience), typeof(PersonMarkKind),
                     typeof(HouseRole), typeof(CleaningState), typeof(NoticeKind),
                 })
        {
            configurationBuilder.Properties(e).HaveConversion<string>().HaveMaxLength(32);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.AddOwnerKeys();
        foreach (Type t in OfHouses)
        {
            modelBuilder.Entity(t).Property<string>("OwnerId").HasMaxLength(200).IsRequired().ValueGeneratedOnAddOrUpdate();
        }

        modelBuilder.Entity<AiChoice>(e =>
        {
            e.ToTable("ai_choice");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.UpdatedBy).HasMaxLength(200);
            e.HasData(new AiChoice());
        });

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
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.HasIndex(x => new { x.OwnerId, x.Archived });
            e.HasMany(x => x.Tenancies).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Prices).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Bookings).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Maintenance).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Facts).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Ledger).WithOne(x => x.House).HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Booking>(e =>
        {
            e.HasKey(x => x.Id);
            e.Ignore(x => x.Nights);
            e.Ignore(x => x.Guest);
            e.HasIndex(x => x.CheckOut).HasDatabaseName("ix_bookings_known_guests").HasFilter("forgotten_at IS NULL");
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.RevisionId).HasMaxLength(64);
            e.Property(x => x.Source).HasMaxLength(100);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Code).HasMaxLength(9);
            e.HasIndex("OwnerId", "Code").IsUnique();
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.HouseId, x.CheckIn });
            e.HasIndex(x => x.ExternalId).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_bookings_dates", "check_out > check_in"));
        });

        modelBuilder.Entity<Tenancy>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(9);
            e.HasIndex("OwnerId", "Code").IsUnique();
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.HouseId, x.StartsOn });
            e.Ignore(x => x.Tenant);
            e.HasIndex(x => x.EndsOn).HasDatabaseName("ix_tenancies_known_tenants").HasFilter("forgotten_at IS NULL");
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_tenancies_dates", "ends_on > starts_on");
                t.HasCheckConstraint("ck_tenancies_tenant", "tenant_name IS NOT NULL OR forgotten_at IS NOT NULL");
            });
        });

        modelBuilder.Entity<Person>(e =>
        {
            e.ToTable("people");
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
        });

        modelBuilder.Entity<PersonMark>(e =>
        {
            e.ToTable("person_marks", t => t.HasCheckConstraint("ck_person_marks_stay", "num_nonnulls(booking_id, tenancy_id) = 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.Fingerprint).HasMaxLength(44);
            e.HasIndex(x => new { x.OwnerId, x.Kind, x.Fingerprint });
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Tenancy>().WithMany().HasForeignKey(x => x.TenancyId).OnDelete(DeleteBehavior.Cascade);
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
            e.Property(x => x.ReviewTopic).HasMaxLength(40);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => new { x.HouseId, x.Status, x.DueDate });
            e.HasIndex(x => x.UpdatedAt).HasDatabaseName("ix_maintenance_tasks_follow_up").HasFilter("follow_up");
        });

        modelBuilder.Entity<LedgerEntry>(e =>
        {
            e.ToTable("ledger_entries", t => t.HasCheckConstraint("ck_ledger_entries_amount", "amount >= 0"));
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.HouseId, x.Date });
            e.HasIndex(x => x.MaintenanceTaskId);
            // A month's rent is paid once.
            e.HasIndex(x => new { x.TenancyId, x.RentMonth }).IsUnique();
            e.HasOne<Tenancy>().WithMany().HasForeignKey(x => x.TenancyId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<HouseFact>(e =>
        {
            e.ToTable("house_facts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.HouseId, x.CreatedAt });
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
            e.HasIndex(x => x.MessagesNextAt);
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

        modelBuilder.Entity<MessageThread>(e =>
        {
            e.ToTable("message_threads", t => t.HasCheckConstraint("ck_message_threads_owner", "gone OR owner_id IS NOT NULL"));
            // One whose house was deleted before owners were kept has none.
            e.Property<string>("OwnerId").IsRequired(false);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.BookingExternalId).HasMaxLength(100);
            e.Property(x => x.Seen).HasMaxLength(300);
            e.HasIndex(x => x.HouseId);
            e.HasIndex(x => x.BookingExternalId);
            e.HasIndex(x => x.RetryAt).HasDatabaseName("ix_message_threads_news").HasFilter("version > taken_version");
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

        modelBuilder.Entity<ChannelLeftover>(e =>
        {
            e.ToTable("channel_leftovers");
            e.HasKey(x => new { x.Kind, x.ExternalId });
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.HasIndex(x => x.OwnerId);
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
        AddTeam(modelBuilder);
        AddCoOwners(modelBuilder);
        AddSupport(modelBuilder);
    }

    /// <summary>The people who own together.</summary>
    private static void AddCoOwners(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CoOwner>(e =>
        {
            e.ToTable("co_owners", t => t.HasCheckConstraint("ck_co_owners_other", "owner_id <> user_id"));
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasIndex(x => new { x.OwnerId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.OwnerId).IsUnique().HasDatabaseName("ix_co_owners_manager").HasFilter("manages");
        });

        modelBuilder.Entity<EndedOwner>(e =>
        {
            e.ToTable("ended_owners");
            e.HasKey(x => x.OwnerId);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasIndex(x => x.UserId);
        });
    }

    /// <summary>What an owner lets the support look at.</summary>
    private static void AddSupport(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SupportVisit>(e =>
        {
            e.ToTable("support_visits", t => t.HasCheckConstraint("ck_support_visits_time", "ends_at > created_at AND ends_at <= created_at + interval '72 hours'"));
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.CodeHash).HasMaxLength(32);
            e.Property(x => x.AllowedBy).HasMaxLength(200);
            e.Property(x => x.StaffId).HasMaxLength(200);
            e.HasIndex(x => x.CodeHash).IsUnique();
            e.HasIndex(x => new { x.OwnerId, x.CreatedAt });
            e.HasIndex(x => x.StaffId);
            e.HasIndex(x => x.EndsAt);
            e.HasMany(x => x.Houses).WithOne().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Looks).WithOne().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SupportVisitHouse>(e =>
        {
            e.ToTable("support_visit_houses");
            e.HasKey(x => new { x.VisitId, x.HouseId });
        });

        modelBuilder.Entity<SupportLook>(e =>
        {
            e.ToTable("support_looks");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.VisitId, x.At });
        });
    }

    /// <summary>The people who help an owner, and the cleanings.</summary>
    private static void AddTeam(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TeamPerson>(e =>
        {
            e.ToTable("team_people");
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasIndex(x => new { x.OwnerId, x.UserId }).IsUnique();
        });

        modelBuilder.Entity<HouseMember>(e =>
        {
            e.ToTable("house_members", t =>
            {
                t.HasCheckConstraint("ck_house_members_contacts", "role = 'Coordinator' OR NOT sees_contacts");
                t.HasCheckConstraint("ck_house_members_role", "role IN ('Coordinator', 'Cleaner')");
            });
            e.HasKey(x => new { x.HouseId, x.UserId });
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasIndex(x => x.UserId);
        });

        modelBuilder.Entity<Invitation>(e =>
        {
            e.ToTable("invitations");
            e.HasKey(x => x.Id);
            e.Property(x => x.OwnerId).HasMaxLength(200);
            e.Property(x => x.InvitedBy).HasMaxLength(200);
            e.Property(x => x.TokenHash).HasMaxLength(32);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.OwnerId, x.CreatedAt });
            e.HasIndex(x => x.ExpiresAt);
            e.HasMany(x => x.Houses).WithOne().HasForeignKey(x => x.InvitationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InvitationHouse>(e =>
        {
            e.ToTable("invitation_houses");
            e.HasKey(x => new { x.InvitationId, x.HouseId });
        });

        modelBuilder.Entity<HouseCode>(e =>
        {
            e.ToTable("house_codes");
            e.HasKey(x => x.Id);
            e.HasOne<House>().WithMany().HasForeignKey(x => x.HouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.HouseId);
        });

        modelBuilder.Entity<CodeView>(e =>
        {
            e.ToTable("code_views");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasOne<HouseCode>().WithMany().HasForeignKey(x => x.CodeId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex("OwnerId", "At");
        });

        modelBuilder.Entity<Cleaning>(e =>
        {
            e.ToTable("cleanings");
            e.HasKey(x => x.Id);
            e.Property(x => x.DoneBy).HasMaxLength(200);
            e.HasIndex(x => new { x.HouseId, x.StayId }).IsUnique();
            e.HasIndex(x => new { x.HouseId, x.LeavesOn });
            e.HasIndex(x => x.LeavesOn).HasDatabaseName("ix_cleanings_planned").HasFilter("state = 'Planned'");
        });

        modelBuilder.Entity<Notice>(e =>
        {
            e.ToTable("notices");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasOne<Cleaning>().WithMany().HasForeignKey(x => x.CleaningId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => x.MailAt).HasDatabaseName("ix_notices_to_mail").HasFilter("mail_at IS NOT NULL");
        });

        modelBuilder.Entity<CleaningWish>(e =>
        {
            e.ToTable("cleaning_wishes");
            e.HasKey(x => x.HouseId);
            e.HasIndex(x => x.AskedAt);
        });

        modelBuilder.Entity<TaskNote>(e =>
        {
            e.ToTable("task_notes");
            e.HasKey(x => x.Id);
            e.Property(x => x.AuthorId).HasMaxLength(200);
            e.HasOne<MaintenanceTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.TaskId, x.WrittenAt });
        });
    }
}
