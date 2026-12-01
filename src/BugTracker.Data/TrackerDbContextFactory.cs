using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BugTracker.Data;

/// <summary>Design-time only: lets dotnet-ef build the context without the application host.</summary>
public sealed class TrackerDbContextFactory : IDesignTimeDbContextFactory<TrackerDbContext>
{
    public TrackerDbContext CreateDbContext(string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), "bugtracker-design-time.db");
        var options = new DbContextOptionsBuilder<TrackerDbContext>().UseSqlite($"Data Source={path}").Options;
        return new TrackerDbContext(options);
    }
}
