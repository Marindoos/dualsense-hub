using DualSenseHub.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database;

public sealed class HubDbContext(DbContextOptions<HubDbContext> options) : DbContext(options)
{
    public DbSet<Game> Games => Set<Game>();
    public DbSet<DatabaseMetadata> DatabaseMetadata => Set<DatabaseMetadata>();
    public DbSet<CompatibilityEntry> CompatibilityEntries => Set<CompatibilityEntry>();
    public DbSet<CompatibilityFeature> CompatibilityFeatures => Set<CompatibilityFeature>();
    public DbSet<SourceEvidence> SourceEvidence => Set<SourceEvidence>();
    public DbSet<Mod> Mods => Set<Mod>();
    public DbSet<ModFeature> ModFeatures => Set<ModFeature>();
    public DbSet<ModVersion> ModVersions => Set<ModVersion>();
    public DbSet<ModInstallScenario> ModInstallScenarios => Set<ModInstallScenario>();
    public DbSet<CatalogVersion> CatalogVersions => Set<CatalogVersion>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Game>(entity =>
        {
            entity.ToTable("Games");
            entity.HasKey(game => game.Id);
            entity.HasIndex(game => game.SteamAppId).IsUnique();
            entity.HasIndex(game => game.InstallPath);
            entity.Property(game => game.Name).IsRequired();
            entity.Property(game => game.InstallPath).IsRequired();
            entity.Property(game => game.DiscoverySource).IsRequired();
            entity.Property(game => game.LastScannedAt).IsRequired();
            entity.Property(game => game.IsInstalled).IsRequired();
        });

        modelBuilder.Entity<DatabaseMetadata>(entity =>
        {
            entity.ToTable("DatabaseMetadata");
            entity.HasKey(metadata => metadata.Id);
            entity.Property(metadata => metadata.SchemaVersion).IsRequired();
        });

        modelBuilder.Entity<CompatibilityEntry>(entity =>
        {
            entity.ToTable("CompatibilityEntries");
            entity.HasKey(entry => entry.Id);
            entity.HasIndex(entry => entry.SteamAppId);
            entity.Property(entry => entry.GameName).IsRequired().HasMaxLength(256);
            entity.Property(entry => entry.Category).HasConversion<string>().IsRequired().HasMaxLength(64);
            entity.Property(entry => entry.SupportStatus).HasConversion<string>().IsRequired().HasMaxLength(64);
            entity.Property(entry => entry.TrustStatus).HasConversion<string>().IsRequired().HasMaxLength(64);
            entity.HasMany(entry => entry.Features)
                .WithOne()
                .HasForeignKey(feature => feature.CompatibilityEntryId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(entry => entry.Sources)
                .WithOne()
                .HasForeignKey(source => source.CompatibilityEntryId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(entry => entry.Mods)
                .WithOne()
                .HasForeignKey(mod => mod.CompatibilityEntryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CompatibilityFeature>(entity =>
        {
            entity.ToTable("CompatibilityFeatures");
            entity.HasKey(feature => feature.Id);
            entity.HasIndex(feature => new { feature.CompatibilityEntryId, feature.Feature }).IsUnique();
            entity.Property(feature => feature.Feature).HasConversion<string>().IsRequired().HasMaxLength(64);
        });

        modelBuilder.Entity<SourceEvidence>(entity =>
        {
            entity.ToTable("SourceEvidence");
            entity.HasKey(source => source.Id);
            entity.HasIndex(source => source.CompatibilityEntryId);
            entity.Property(source => source.Source).IsRequired().HasMaxLength(512);
            entity.Property(source => source.Url).HasMaxLength(2048);
            entity.Property(source => source.Identifier).HasMaxLength(256);
        });

        modelBuilder.Entity<Mod>(entity =>
        {
            entity.ToTable("Mods");
            entity.HasKey(mod => mod.Id);
            entity.HasIndex(mod => mod.CompatibilityEntryId);
            entity.HasIndex(mod => mod.SteamAppId);
            entity.Property(mod => mod.Id).HasMaxLength(128);
            entity.Property(mod => mod.Name).IsRequired().HasMaxLength(256);
            entity.Property(mod => mod.Category).HasConversion<string>().IsRequired().HasMaxLength(64);
            entity.Property(mod => mod.SourceUrl).IsRequired().HasMaxLength(2048);
            entity.Property(mod => mod.DownloadUrl).HasMaxLength(2048);
            entity.Property(mod => mod.Version).IsRequired().HasMaxLength(128);
            entity.Property(mod => mod.SupportedGameVersions).HasMaxLength(512);
            entity.Property(mod => mod.TrustStatus).HasConversion<string>().IsRequired().HasMaxLength(64);
            entity.Property(mod => mod.ExpectedSha256).HasMaxLength(64);
            entity.HasMany(mod => mod.Features)
                .WithOne()
                .HasForeignKey(feature => feature.ModId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(mod => mod.Versions)
                .WithOne()
                .HasForeignKey(version => version.ModId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(mod => mod.InstallScenarios)
                .WithOne()
                .HasForeignKey(scenario => scenario.ModId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ModFeature>(entity =>
        {
            entity.ToTable("ModFeatures");
            entity.HasKey(feature => feature.Id);
            entity.HasIndex(feature => new { feature.ModId, feature.Feature }).IsUnique();
            entity.Property(feature => feature.ModId).HasMaxLength(128);
            entity.Property(feature => feature.Feature).HasConversion<string>().IsRequired().HasMaxLength(64);
        });

        modelBuilder.Entity<ModVersion>(entity =>
        {
            entity.ToTable("ModVersions");
            entity.HasKey(version => version.Id);
            entity.HasIndex(version => new { version.ModId, version.Version }).IsUnique();
            entity.Property(version => version.ModId).HasMaxLength(128);
            entity.Property(version => version.Version).IsRequired().HasMaxLength(128);
            entity.Property(version => version.DownloadUrl).HasMaxLength(2048);
            entity.Property(version => version.SupportedGameVersions).HasMaxLength(512);
            entity.Property(version => version.ExpectedSha256).HasMaxLength(64);
        });

        modelBuilder.Entity<ModInstallScenario>(entity =>
        {
            entity.ToTable("ModInstallScenarios");
            entity.HasKey(scenario => new { scenario.ModId, scenario.ModVersion });
            entity.HasIndex(scenario => scenario.ScenarioId).IsUnique();
            entity.Property(scenario => scenario.ModId).HasMaxLength(128);
            entity.Property(scenario => scenario.ModVersion).IsRequired().HasMaxLength(128);
            entity.Property(scenario => scenario.ScenarioId).IsRequired().HasMaxLength(128);
            entity.Property(scenario => scenario.ScenarioJson).IsRequired();
        });

        modelBuilder.Entity<CatalogVersion>(entity =>
        {
            entity.ToTable("CatalogVersions");
            entity.HasKey(version => version.Id);
            entity.HasIndex(version => version.DatabaseVersion).IsUnique();
            entity.HasIndex(version => version.IsCurrent);
            entity.HasIndex(version => version.PreviousVersionId);
            entity.Property(version => version.DatabaseVersion).IsRequired().HasMaxLength(128);
            entity.Property(version => version.ContentHash).IsRequired().HasMaxLength(64);
            entity.Property(version => version.PayloadJson).IsRequired();
            entity.HasOne<CatalogVersion>()
                .WithMany()
                .HasForeignKey(version => version.PreviousVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
