using DualSenseHub.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database;

public sealed class HubDbContext(DbContextOptions<HubDbContext> options) : DbContext(options)
{
    public DbSet<Game> Games => Set<Game>();
    public DbSet<DatabaseMetadata> DatabaseMetadata => Set<DatabaseMetadata>();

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
    }
}
