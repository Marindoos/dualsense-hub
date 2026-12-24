using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database;

public static class DatabaseOptions
{
    public static DbContextOptions<HubDbContext> Create(string databasePath)
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlite($"Data Source={databasePath};Pooling=False")
            .Options;
        return options;
    }
}
