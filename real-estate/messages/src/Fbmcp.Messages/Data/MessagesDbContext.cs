// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Auth.Database;
using Fbmcp.Crud.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fbmcp.Messages.Data;

public sealed class MessagesDbContext(DbContextOptions<MessagesDbContext> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<AiChoice> AiChoices => Set<AiChoice>();
    public DbSet<Message> Messages => Set<Message>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.UseSealed();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.AddOwnerKeys();
        modelBuilder.Entity<AiChoice>(e =>
        {
            e.ToTable("ai_choice");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.UpdatedBy).HasMaxLength(200);
            e.HasData(new AiChoice());
        });
        modelBuilder.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.OwnerId).HasMaxLength(64);
            e.Property(x => x.Platform).HasMaxLength(100);
            e.HasIndex(x => new { x.OwnerId, x.LastAt });
            e.Property(x => x.DraftState).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.DraftBasis).HasMaxLength(64);
            e.HasIndex(x => x.LastGuestAt);
            e.HasIndex(x => x.ReadAgainAt).HasFilter("read_again_at IS NOT NULL");
        });
        modelBuilder.Entity<Message>(e =>
        {
            e.ToTable("messages");
            // The conversation's owner, whom the database fills in itself.
            e.Property<string>("OwnerId").HasMaxLength(64).IsRequired().ValueGeneratedOnAddOrUpdate();
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ConversationId).HasMaxLength(64);
            e.Property(x => x.ExternalId).HasMaxLength(64);
            e.Property(x => x.From).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            e.HasOne(x => x.Conversation).WithMany(x => x.Messages).HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ConversationId, x.At });
            e.HasIndex(x => new { x.ConversationId, x.ExternalId }).IsUnique();
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>: no database is opened.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<MessagesDbContext>
{
    public MessagesDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<MessagesDbContext>().UseNpgsql("Host=localhost;Database=fbmcp_messages").UseSnakeCaseNamingConvention().Options);
}
