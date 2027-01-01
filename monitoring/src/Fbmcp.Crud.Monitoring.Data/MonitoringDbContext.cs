// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;

namespace Fbmcp.Crud.Monitoring.Data;

public sealed class MonitoringDbContext(DbContextOptions<MonitoringDbContext> options) : DbContext(options)
{
    public DbSet<IncidentSetting> IncidentSettings => Set<IncidentSetting>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<IncidentEvidence> IncidentEvidence => Set<IncidentEvidence>();
    public DbSet<IncidentTimelineEntry> IncidentTimeline => Set<IncidentTimelineEntry>();
    public DbSet<BridgeConnection> Bridges => Set<BridgeConnection>();
    public DbSet<ExternalIssueLink> ExternalLinks => Set<ExternalIssueLink>();
    public DbSet<SyncOutboxItem> SyncOutbox => Set<SyncOutboxItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ModelBuilder b = modelBuilder;
        b.Entity<IncidentSetting>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.WorkspaceSlug).HasMaxLength(120);
            e.Property(x => x.UpdatedBy).HasMaxLength(200);
            e.HasIndex(x => x.WorkspaceSlug).IsUnique();
            e.HasOne(x => x.DefaultBridge)
                .WithMany()
                .HasForeignKey(x => x.DefaultBridgeId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Incident>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Key).HasMaxLength(32);
            e.Property(x => x.WorkspaceSlug).HasMaxLength(120);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(16_000);
            e.Property(x => x.AssigneeUserId).HasMaxLength(120);
            e.Property(x => x.AssigneeName).HasMaxLength(200);
            e.Property(x => x.ReporterUserId).HasMaxLength(120);
            e.Property(x => x.ReporterName).HasMaxLength(200);
            e.Property(x => x.PrimaryEntity).HasMaxLength(200);
            e.Property(x => x.PrimaryWorkflowId).HasMaxLength(200);
            e.Property(x => x.AlertFingerprint).HasMaxLength(64);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.WorkspaceSlug, x.Key }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceSlug, x.Status, x.Severity });
            e.HasIndex(x => new { x.WorkspaceSlug, x.AlertFingerprint });
        });

        b.Entity<IncidentEvidence>(e =>
        {
            e.HasKey(x => x.Id);
            // The program makes the id. Without this, one that is added to a stored incident is taken for a stored one.
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.WorkflowId).HasMaxLength(200);
            e.Property(x => x.Entity).HasMaxLength(200);
            e.Property(x => x.RuleId).HasMaxLength(200);
            e.Property(x => x.RecordId).HasMaxLength(200);
            e.Property(x => x.Summary).HasMaxLength(500);
            e.Property(x => x.DeepLinkQuery).HasMaxLength(2000);
            e.HasOne(x => x.Incident)
                .WithMany(i => i.Evidence)
                .HasForeignKey(x => x.IncidentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<IncidentTimelineEntry>(e =>
        {
            e.HasKey(x => x.Id);
            // The program makes the id. Without this, one that is added to a stored incident is taken for a stored one.
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.AuthorUserId).HasMaxLength(120);
            e.Property(x => x.AuthorName).HasMaxLength(200);
            e.Property(x => x.Source).HasMaxLength(64);
            e.Property(x => x.Body).HasMaxLength(16_000);
            e.Property(x => x.ExternalCommentId).HasMaxLength(200);
            e.HasIndex(x => new { x.IncidentId, x.CreatedAt });
            e.HasOne(x => x.Incident)
                .WithMany(i => i.Timeline)
                .HasForeignKey(x => x.IncidentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BridgeConnection>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.WorkspaceSlug).HasMaxLength(120);
            e.Property(x => x.BaseUrl).HasMaxLength(500);
            e.Property(x => x.AuthType).HasMaxLength(64);
            e.Property(x => x.Username).HasMaxLength(200);
            e.Property(x => x.ProjectKey).HasMaxLength(64);
            e.Property(x => x.IssueType).HasMaxLength(64);
        });

        b.Entity<ExternalIssueLink>(e =>
        {
            e.HasKey(x => x.Id);
            // The program makes the id. Without this, one that is added to a stored incident is taken for a stored one.
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ExternalId).HasMaxLength(200);
            e.Property(x => x.ExternalKey).HasMaxLength(120);
            e.Property(x => x.ExternalUrl).HasMaxLength(1000);
            e.Property(x => x.ExternalStatusRaw).HasMaxLength(120);
            e.Property(x => x.LastSyncError).HasMaxLength(2000);
            e.HasIndex(x => x.IncidentId).IsUnique();
            e.HasIndex(x => new { x.BridgeId, x.ExternalId });
            e.HasOne(x => x.Incident)
                .WithOne(i => i.ExternalLink)
                .HasForeignKey<ExternalIssueLink>(x => x.IncidentId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Bridge)
                .WithMany()
                .HasForeignKey(x => x.BridgeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SyncOutboxItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
    }
}
