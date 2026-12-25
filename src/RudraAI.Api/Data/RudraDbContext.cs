using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Data;

public class RudraDbContext(DbContextOptions<RudraDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<ModelRecord> Models => Set<ModelRecord>();
    public DbSet<ChatSession> ChatSessions => Set<ChatSession>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<UsageLog> UsageLogs => Set<UsageLog>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();
    public DbSet<KnowledgeChunk> KnowledgeChunks => Set<KnowledgeChunk>();
    public DbSet<WorkspaceRun> WorkspaceRuns => Set<WorkspaceRun>();
    public DbSet<WorkspaceStep> WorkspaceSteps => Set<WorkspaceStep>();
    public DbSet<WorkspaceChange> WorkspaceChanges => Set<WorkspaceChange>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.PasswordHash).IsRequired();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.Username).IsUnique();
        });

        b.Entity<ApiKey>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.KeyPrefix).HasMaxLength(16).IsRequired();
            e.Property(x => x.KeyHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.HasOne(x => x.User).WithMany(u => u.ApiKeys)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ModelRecord>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(100).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            e.Property(x => x.FilePath).HasMaxLength(500).IsRequired();
            e.Property(x => x.Quantization).HasMaxLength(50);
            e.HasIndex(x => x.Slug).IsUnique();
        });

        b.Entity<ChatSession>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(200);
            e.HasOne(x => x.User).WithMany(u => u.ChatSessions)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Model).WithMany()
                .HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.UpdatedAt);
        });

        b.Entity<ChatMessage>(e =>
        {
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.Session).WithMany(s => s.Messages)
                .HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SessionId, x.CreatedAt });
        });

        b.Entity<UsageLog>(e =>
        {
            e.Property(x => x.Endpoint).HasMaxLength(200).IsRequired();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ApiKey).WithMany().HasForeignKey(x => x.ApiKeyId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Model).WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.CreatedAt);
        });

        b.Entity<SystemSetting>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Value).IsRequired();
        });

        b.Entity<KnowledgeDocument>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.HasMany(x => x.Chunks).WithOne(c => c.Document)
                .HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<KnowledgeChunk>(e =>
        {
            e.Property(x => x.Content).IsRequired();
            e.HasIndex(x => x.DocumentId);
        });

        b.Entity<WorkspaceRun>(e =>
        {
            e.Property(x => x.ProjectPath).HasMaxLength(500).IsRequired();
            e.Property(x => x.Prompt).IsRequired();
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.ModelSlug).HasMaxLength(100);
            e.Property(x => x.Error).HasMaxLength(2_000);
            e.HasOne(x => x.User).WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Steps).WithOne(s => s.Run)
                .HasForeignKey(s => s.RunId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ProjectPath, x.CreatedAt });
        });

        b.Entity<WorkspaceStep>(e =>
        {
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Path).HasMaxLength(500);
            e.Property(x => x.Summary).HasMaxLength(1_000).IsRequired();
            e.HasIndex(x => new { x.RunId, x.Index }).IsUnique();
        });

        b.Entity<WorkspaceChange>(e =>
        {
            e.Property(x => x.ProjectPath).HasMaxLength(500).IsRequired();
            e.Property(x => x.Path).HasMaxLength(500).IsRequired();
            e.Property(x => x.PreviousPath).HasMaxLength(500);
            e.Property(x => x.BackupPath).HasMaxLength(500);
            e.Property(x => x.BeforeHash).HasMaxLength(64);
            e.Property(x => x.AfterHash).HasMaxLength(64);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.Run).WithMany()
                .HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.ProjectPath, x.CreatedAt });
        });
    }
}
