using BugTracker.Core.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BugTracker.Data;

public sealed class LinkRow
{
    public int SourceId { get; set; }
    public int TargetId { get; set; }
    public string LinkType { get; set; } = "";
}

public sealed class RevisionRow
{
    public int WorkItemId { get; set; }
    public int Rev { get; set; }
    public DateTime ChangedUtc { get; set; }
    public string State { get; set; } = "";
    public string? AssignedToKey { get; set; }
    public int? IterationId { get; set; }
    public string IterationPath { get; set; } = "";
    public double? Estimate { get; set; }
}

public sealed class IterationRow
{
    public int Id { get; set; }
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public DateOnly? Start { get; set; }
    public DateOnly? Finish { get; set; }
}

public sealed class AttributionRow
{
    public int BugId { get; set; }
    public AttributionStatus Status { get; set; }
    public AttributionMethod? Method { get; set; }
    public string? Rule { get; set; }
    public ReviewReason? ReviewReason { get; set; }
    public OutOfScopeReason? OutOfScopeReason { get; set; }
    public bool Deferred { get; set; }
    public int? FoundSprintIterationId { get; set; }
}

public sealed class ShareRow
{
    public int Id { get; set; }
    public int BugId { get; set; }
    public int CauseItemId { get; set; }
    public string DeveloperKey { get; set; } = "";
    public int? SprintIterationId { get; set; }
    public double Weight { get; set; }
    public int? LagDays { get; set; }
}

public sealed class ReviewRow
{
    public int Id { get; set; }
    public int BugId { get; set; }
    public ReviewOutcome Outcome { get; set; }
    public string ChoicesJson { get; set; } = "[]";
    public DateTime DecidedUtc { get; set; }
    public string CandidateSnapshotJson { get; set; } = "";
    public string? SpotCheckRule { get; set; }
    public int? SpotCheckPickItemId { get; set; }
}

public sealed class SpotCheckRow
{
    public int BugId { get; set; }
    public string Rule { get; set; } = "";
    public int PickItemId { get; set; }
    public DateTime SampledUtc { get; set; }
}

public sealed class NoteRow
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public string Text { get; set; } = "";
}

public sealed class ScanRunRow
{
    public int Id { get; set; }
    public ScanKind Kind { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public ScanResult Result { get; set; }
    public int ItemsFetched { get; set; }
    public int RevisionsFetched { get; set; }
    public string? Error { get; set; }
    public string? Detail { get; set; }
}

public sealed class KeyValueRow
{
    public string Key { get; set; } = "";
    public string Json { get; set; } = "";
}

public class TrackerDbContext(DbContextOptions<TrackerDbContext> options) : DbContext(options)
{
    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<LinkRow> Links => Set<LinkRow>();
    public DbSet<RevisionRow> Revisions => Set<RevisionRow>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<IterationRow> Iterations => Set<IterationRow>();
    public DbSet<AttributionRow> Attributions => Set<AttributionRow>();
    public DbSet<ShareRow> Shares => Set<ShareRow>();
    public DbSet<ReviewRow> Reviews => Set<ReviewRow>();
    public DbSet<SpotCheckRow> SpotChecks => Set<SpotCheckRow>();
    public DbSet<NoteRow> Notes => Set<NoteRow>();
    public DbSet<ScanRunRow> ScanRuns => Set<ScanRunRow>();
    public DbSet<KeyValueRow> KeyValues => Set<KeyValueRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // SQLite hands DateTime back as Unspecified; everything stored here is UTC.
        builder.Properties<DateTime>().HaveConversion<UtcConverter>();
        builder.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<WorkItem>(e =>
        {
            e.ToTable("WorkItems");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => x.ParentId);
        });
        b.Entity<LinkRow>(e =>
        {
            e.ToTable("Links");
            e.HasKey(x => new { x.SourceId, x.TargetId, x.LinkType });
        });
        b.Entity<RevisionRow>(e =>
        {
            e.ToTable("Revisions");
            e.HasKey(x => new { x.WorkItemId, x.Rev });
        });
        b.Entity<Person>(e =>
        {
            e.ToTable("People");
            e.HasKey(x => x.Key);
        });
        b.Entity<IterationRow>(e =>
        {
            e.ToTable("Iterations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });
        b.Entity<AttributionRow>(e =>
        {
            e.ToTable("Attributions");
            e.HasKey(x => x.BugId);
            e.Property(x => x.BugId).ValueGeneratedNever();
        });
        b.Entity<ShareRow>(e =>
        {
            e.ToTable("Shares");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.BugId);
        });
        b.Entity<ReviewRow>(e =>
        {
            e.ToTable("Reviews");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.BugId);
        });
        b.Entity<SpotCheckRow>(e =>
        {
            e.ToTable("SpotChecks");
            e.HasKey(x => x.BugId);
            e.Property(x => x.BugId).ValueGeneratedNever();
        });
        b.Entity<NoteRow>(e =>
        {
            e.ToTable("Notes");
            e.HasKey(x => x.Id);
        });
        b.Entity<ScanRunRow>(e =>
        {
            e.ToTable("ScanRuns");
            e.HasKey(x => x.Id);
        });
        b.Entity<KeyValueRow>(e =>
        {
            e.ToTable("KeyValues");
            e.HasKey(x => x.Key);
        });
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? v.Value.ToUniversalTime() : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
