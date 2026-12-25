using DualSenseHub.Database;
using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database.Tests;

internal sealed class TestDatabase : IDisposable
{
    private readonly string _directory;

    public TestDatabase()
    {
        _directory = Path.Combine(Path.GetTempPath(), "DualSenseHub.DatabaseTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        DatabasePath = Path.Combine(_directory, "test.db");
        Options = DatabaseOptions.Create(DatabasePath);
    }

    public string DatabasePath { get; }
    public DbContextOptions<HubDbContext> Options { get; }

    public async Task InitializeAsync()
    {
        await DatabaseInitializer.InitializeAsync(Options);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
