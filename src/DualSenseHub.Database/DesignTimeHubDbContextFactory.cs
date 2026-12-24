using Microsoft.EntityFrameworkCore.Design;

namespace DualSenseHub.Database;

public sealed class DesignTimeHubDbContextFactory : IDesignTimeDbContextFactory<HubDbContext>
{
    public HubDbContext CreateDbContext(string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), "DualSenseHub-design-time.db");
        return new HubDbContext(DatabaseOptions.Create(path));
    }
}
