using System.Globalization;
using System.Text.Json;
using BugTracker.Ado;
using BugTracker.App.Scanning;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BugTracker.App.Tests;

/// <summary>A temp-file store, a <see cref="FakeAdoClient"/> reached through a counting factory, and a clock at noon UTC
/// on the chosen day. Item dates are ISO strings read as UTC; a bare date is midnight.</summary>
public sealed class ScannerFixture : IDisposable
{
    public const string DevA = "dev-a@example.test";
    public const string DevB = "dev-b@example.test";
    public const string BugType = "Bug";
    public const string StoryType = "User Story";
    public const string FeatureType = "Feature";
    public const string EpicType = "Epic";
    public const string New = "New";
    public const string Coding = "Coding";
    public const string AwaitingTest = "Awaiting Test";
    public const string Closed = "Closed";
    public const string Removed = "Removed";
    public const string Paused = "Paused";
    public const string Project = "Demo";

    private const string LongAgo = "2025-01-01";

    private static readonly DateOnly DefaultToday = new(2026, 3, 10);
    private static readonly DateOnly TrackingStart = new(2026, 1, 1);

    private static readonly Dictionary<string, string> PersonNames = new()
    {
        [DevA] = "Developer A",
        [DevB] = "Developer B",
    };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bugtracker-scanner-" + Guid.NewGuid().ToString("N"));

    private ScannerFixture(DateOnly today)
    {
        Directory.CreateDirectory(_dir);
        var options = new DbContextOptionsBuilder<TrackerDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "scanner.db")}").Options;
        Store = new TrackerStore(new TestDbFactory(options));
        Time = new FakeTimeProvider(new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));
        Factory = new CountingClientFactory(Ado);
        Scanner = NewScanner();
        Settings = DefaultSettings();
        AddMonthlySprints();
    }

    public static async Task<ScannerFixture> CreateAsync(DateOnly? today = null)
    {
        var f = new ScannerFixture(today ?? DefaultToday);
        await f.Store.MigrateAsync();
        await f.Store.SaveSettingsAsync(f.Settings);
        await f.Store.UpsertPeopleAsync(PersonNames.Select(p => (p.Key, p.Value)).ToList());
        foreach (var key in PersonNames.Keys)
            await f.Store.SetPersonFlagsAsync(key, isDeveloper: true, isActive: true, isMe: false);
        return f;
    }

    public FakeAdoClient Ado { get; } = new();
    public FakeTimeProvider Time { get; }
    public TrackerStore Store { get; }
    public CountingClientFactory Factory { get; }
    public Scanner Scanner { get; }
    public TrackerSettings Settings { get; private set; }
    public DateOnly Today => DateOnly.FromDateTime(Time.GetUtcNow().UtcDateTime);

    public Scanner NewScanner() => new(Store, Factory, Time, NullLogger<Scanner>.Instance);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    /// <summary>Today at the given hour, as an ISO string for the item helpers.</summary>
    public string TodayAt(int hour) => Today.ToDateTime(new TimeOnly(hour, 0)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",
        CultureInfo.InvariantCulture);

    public string DaysAgo(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void AddFeature(int id, int? parent = null, string type = FeatureType)
        => AddItem(id, type, parent, [new Step(New, null, LongAgo)], []);

    public void AddEpic(int id) => AddFeature(id, type: EpicType);

    /// <summary>New and Coding under <paramref name="developer"/> at <paramref name="created"/>, then Awaiting Test
    /// at <paramref name="finished"/> when given.</summary>
    public void AddStory(int id, int? parent, string created, string developer, string? finished = null)
    {
        List<Step> steps = [new(New, null, created), new(Coding, developer, created)];
        if (finished is not null) steps.Add(new Step(AwaitingTest, developer, finished));
        AddItem(id, StoryType, parent, steps, []);
    }

    public void AddBug(int id, string created, int? parent = null, int[]? related = null)
        => AddItem(id, BugType, parent, [new Step(New, null, created)], related ?? []);

    /// <summary>Appends a revision and moves the item's rev, state and changed date with it.</summary>
    public void AddRevision(int id, string state, string? assignedTo, string at)
    {
        var revisions = Ado.Revisions[id];
        var fields = RevisionFields(new Step(state, assignedTo, at));
        revisions.Add(new AdoRevision(id, revisions.Count + 1, fields));
        Update(id, item =>
        {
            var merged = new Dictionary<string, JsonElement>(item.Fields);
            foreach (var (key, value) in fields) merged[key] = value;
            return item with { Rev = revisions.Count, Fields = merged };
        });
    }

    /// <summary>A new revision with nothing but the change date moved.</summary>
    public void Touch(int id, string at)
    {
        var last = Ado.Revisions[id][^1];
        AddRevision(id, last.Fields["System.State"].GetString()!, AdoMapper.ToPerson(last)?.Key, at);
    }

    /// <summary>Adds the link without moving the item's rev or changed date.</summary>
    public void AddRelated(int source, int target)
        => Update(source, i => i with { Relations = [.. i.Relations, new AdoRelation(LinkTypes.Related, target)] });

    /// <summary>Changes the field without moving the item's rev or changed date.</summary>
    public void SetField(int id, string field, string value)
        => Update(id, i => i with { Fields = new Dictionary<string, JsonElement>(i.Fields) { [field] = Json(value) } });

    /// <summary>Re-parents the item, bumping its rev and changed date, and adds the child link on the new parent.</summary>
    public void SetParent(int id, int parent, string at)
    {
        Update(id, i => i with
        {
            Relations = [.. i.Relations.Where(r => r.Rel != LinkTypes.Parent), new AdoRelation(LinkTypes.Parent, parent)],
        });
        AddChildLink(parent, id);
        Touch(id, at);
    }

    /// <summary>Drops the field without moving the item's rev or changed date.</summary>
    public void RemoveField(int id, string field)
        => Update(id, i => i with { Fields = i.Fields.Where(kv => kv.Key != field).ToDictionary() });

    public void Remove(int id) => Ado.Items.RemoveAll(i => i.Id == id);

    public async Task SetWatermarkAsync(DateOnly watermark)
        => await Store.SaveScanStateAsync(await Store.GetScanStateAsync() with { Watermark = watermark });

    public async Task UpdateSettingsAsync(Func<TrackerSettings, TrackerSettings> change)
    {
        Settings = change(Settings);
        await Store.SaveSettingsAsync(Settings);
    }

    public async Task<Attribution> AttributionOfAsync(int bugId)
        => (await Store.GetAttributionsAsync()).Single(a => a.BugId == bugId);

    public async Task<IReadOnlyDictionary<int, WorkItem>> StoredItemsAsync()
        => (await Store.LoadSnapshotAsync(Settings)).Items;

    private sealed record Step(string State, string? AssignedTo, string At);

    private void AddItem(int id, string type, int? parent, List<Step> steps, int[] related)
    {
        var revisions = steps.Select((s, i) => new AdoRevision(id, i + 1, RevisionFields(s))).ToList();
        var fields = new Dictionary<string, JsonElement>(revisions[^1].Fields)
        {
            ["System.TeamProject"] = Json(Project),
            ["System.WorkItemType"] = Json(type),
            ["System.Title"] = Json($"{type} {id}"),
            ["System.CreatedDate"] = revisions[0].Fields["System.ChangedDate"],
            ["System.AreaPath"] = Json(Project),
        };
        var relations = related.Select(t => new AdoRelation(LinkTypes.Related, t)).ToList();
        if (parent is { } p)
        {
            relations.Add(new AdoRelation(LinkTypes.Parent, p));
            AddChildLink(p, id);
        }
        Ado.Items.Add(new AdoWorkItem(id, revisions.Count, fields, relations));
        Ado.Revisions[id] = revisions;
    }

    private void AddChildLink(int parent, int child)
        => Update(parent, i => i with { Relations = [.. i.Relations, new AdoRelation(LinkTypes.Child, child)] });

    private void Update(int id, Func<AdoWorkItem, AdoWorkItem> change)
    {
        var index = Ado.Items.FindIndex(i => i.Id == id);
        if (index < 0) throw new ArgumentException($"Item {id} is not in the fake.", nameof(id));
        Ado.Items[index] = change(Ado.Items[index]);
    }

    private static Dictionary<string, JsonElement> RevisionFields(Step step)
    {
        var fields = new Dictionary<string, JsonElement>
        {
            ["System.State"] = Json(step.State),
            ["System.ChangedDate"] = Json(Utc(step.At).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
        };
        if (step.AssignedTo is { } key)
            fields["System.AssignedTo"] = Json(new Dictionary<string, string>
                { ["id"] = key, ["uniqueName"] = key, ["displayName"] = PersonNames.GetValueOrDefault(key, key) });
        return fields;
    }

    private static DateTime Utc(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value);

    private void AddMonthlySprints()
    {
        Ado.Iterations.Add(new IterationNode(1, Project, Project, null, null));
        for (var start = new DateOnly(2025, 1, 1); start.Year <= 2026; start = start.AddMonths(1))
        {
            var name = start.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            Ado.Iterations.Add(new IterationNode(start.Year * 100 + start.Month, $@"{Project}\{name}", name, start,
                start.AddMonths(1).AddDays(-1)));
        }
    }

    private static TrackerSettings DefaultSettings()
    {
        var states = new Dictionary<string, StateCategory>
        {
            [New] = StateCategory.New,
            [Coding] = StateCategory.InDevelopment,
            [AwaitingTest] = StateCategory.Resolved,
            [Closed] = StateCategory.Closed,
            [Removed] = StateCategory.Ignored,
            [Paused] = StateCategory.OnHold,
        };
        return new TrackerSettings
        {
            ProjectUrl = "https://dev.azure.com/demo-org/Demo",
            TrackingStartDate = TrackingStart,
            BugTypes = [BugType],
            StoryTypes = [StoryType],
            States = new() { [BugType] = new(states), [StoryType] = new(states) },
            IterationRootPath = Project,
        };
    }

    private sealed class TestDbFactory(DbContextOptions<TrackerDbContext> options) : IDbContextFactory<TrackerDbContext>
    {
        public TrackerDbContext CreateDbContext() => new(options);
    }
}

/// <summary>Counts <see cref="Create"/> calls. Each client delegates to the shared fake, and also records the ids of every
/// item fetch, which the fake's <c>Calls</c> log does not.</summary>
public sealed class CountingClientFactory(FakeAdoClient fake) : IAdoClientFactory
{
    public int Created { get; private set; }
    public List<int> RequestedItemIds { get; } = [];
    public Exception? CreateFailure { get; set; }
    public Exception? RevisionsFailure { get; set; }

    /// <summary>When set, <see cref="RevisionsFailure"/> applies to this item's revisions only.</summary>
    public int? RevisionsFailureItemId { get; set; }

    public IAdoClient Create()
    {
        Created++;
        if (CreateFailure is not null) throw CreateFailure;
        return new RecordingClient(fake, this);
    }

    public IAdoClient Create(string projectUrl, string pat, int maxRequestsPerMinute) => new RecordingClient(fake, this);

    private sealed class RecordingClient(FakeAdoClient fake, CountingClientFactory owner) : IAdoClient
    {
        public int ThrottleWaits => fake.ThrottleWaits;

        public Task<IReadOnlyList<int>> FindChangedSinceAsync(IReadOnlyCollection<string> types, DateOnly since,
            CancellationToken ct) => fake.FindChangedSinceAsync(types, since, ct);

        public Task<IReadOnlyList<int>> FindCreatedBetweenAsync(IReadOnlyCollection<string> types, DateOnly fromInclusive,
            DateOnly toExclusive, CancellationToken ct) => fake.FindCreatedBetweenAsync(types, fromInclusive, toExclusive, ct);

        public Task<IReadOnlyList<AdoWorkItem>> GetWorkItemsAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
        {
            owner.RequestedItemIds.AddRange(ids);
            return fake.GetWorkItemsAsync(ids, ct);
        }

        public Task<IReadOnlyList<AdoRevision>> GetRevisionsAsync(int id, CancellationToken ct)
            => owner.RevisionsFailure is { } failure && (owner.RevisionsFailureItemId ?? id) == id
                ? Task.FromException<IReadOnlyList<AdoRevision>>(failure)
                : fake.GetRevisionsAsync(id, ct);

        public Task<IReadOnlyList<IterationNode>> GetIterationsAsync(CancellationToken ct) => fake.GetIterationsAsync(ct);

        public Task<IReadOnlyList<string>> GetStatesAsync(string workItemType, CancellationToken ct)
            => fake.GetStatesAsync(workItemType, ct);
    }
}
