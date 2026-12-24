using DualSenseHub.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(DbContextOptions<HubDbContext> options, CancellationToken cancellationToken = default)
    {
        await using var db = new HubDbContext(options);
        await db.Database.MigrateAsync(cancellationToken);

        if (!await db.DatabaseMetadata.AnyAsync(cancellationToken))
        {
            db.DatabaseMetadata.Add(new DatabaseMetadata { Id = 1, SchemaVersion = 1 });
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
