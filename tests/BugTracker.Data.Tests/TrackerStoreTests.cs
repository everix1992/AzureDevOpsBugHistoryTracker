using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BugTracker.Data.Tests;

public sealed class TrackerStoreTests : IDisposable
{
    private sealed class TestFactory(DbContextOptions<TrackerDbContext> options) : IDbContextFactory<TrackerDbContext>
    {
        public TrackerDbContext CreateDbContext() => new(options);
    }

    private static readonly DateTime T0 = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bugtracker-tests-" + Guid.NewGuid().ToString("N"));
    private readonly TrackerStore _store;

    public TrackerStoreTests()
    {
        Directory.CreateDirectory(_dir);
        var options = new DbContextOptionsBuilder<TrackerDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "t.db")}").Options;
        _store = new TrackerStore(new TestFactory(options));
        _store.MigrateAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    private static WorkItem Item(int id, int rev = 1, string state = "New", bool gone = false) => new()
    {
        Id = id, Type = "Bug", Title = $"Item {id}", State = state, CreatedUtc = T0, ChangedUtc = T0, Rev = rev,
        AreaPath = "Demo", IterationPath = "Demo\\Sprint 1", IterationId = 5, Estimate = 3, IsGone = gone,
    };

    private static Revision Rev(int item, int rev) =>
        new(item, rev, T0.AddHours(rev), "Active", "dev-a@example.test", 5, "Demo\\Sprint 1", 2);

    private static ReviewDecision Decision(int bug, ReviewOutcome outcome = ReviewOutcome.Attribute,
        string? rule = null, int? pick = null) =>
        new(bug, outcome, [new ReviewChoice(10, "dev-a@example.test"), new ReviewChoice(11, null)], T0,
            "{\"candidates\":[10,11]}", rule, pick);

    [Fact]
    public async Task Settings_DefaultThenRoundTrip()
    {
        Assert.Equivalent(new TrackerSettings(), await _store.GetSettingsAsync());

        var saved = new TrackerSettings
        {
            ProjectUrl = "https://example.test/Demo",
            TrackingStartDate = new DateOnly(2026, 1, 5),
            BugTypes = ["Bug", "Defect"],
            States = new() { ["Bug"] = new() { ["Closed"] = StateCategory.Closed, ["New"] = StateCategory.New } },
            ExcludedAncestorIds = [4, 5],
            Port = 6000,
        };
        await _store.SaveSettingsAsync(saved);

        Assert.Equivalent(saved, await _store.GetSettingsAsync());
    }

    [Fact]
    public async Task UpsertWorkItems_IgnoresLowerRev()
    {
        await _store.UpsertWorkItemsAsync([Item(1, 9, "Closed")], [new WorkItemLink(1, 2, LinkTypes.Related)]);
        await _store.UpsertWorkItemsAsync([Item(1, 8, "New")], [new WorkItemLink(1, 3, LinkTypes.Related)]);

        var snap = await _store.LoadSnapshotAsync(new TrackerSettings());
        Assert.Equal(9, snap.Items[1].Rev);
        Assert.Equal("Closed", snap.Items[1].State);
        Assert.Equal([2], snap.LinksBySource[1].Select(l => l.TargetId));
    }

    [Fact]
    public async Task MarkGone_SetsFlagAndKeepsItem()
    {
        await _store.UpsertWorkItemsAsync([Item(1)], []);
        await _store.MarkGoneAsync([1]);

        var gone = await _store.LoadSnapshotAsync(new TrackerSettings());
        Assert.True(gone.Items[1].IsGone);

        await _store.UpsertWorkItemsAsync([Item(1, 2, gone: true)], []);
        Assert.True((await _store.LoadSnapshotAsync(new TrackerSettings())).Items[1].IsGone);

        await _store.UpsertWorkItemsAsync([Item(1, 3, gone: false)], []);
        Assert.False((await _store.LoadSnapshotAsync(new TrackerSettings())).Items[1].IsGone);
    }

    [Fact]
    public async Task ResetData_KeepsOnlySettings()
    {
        var settings = new TrackerSettings { ProjectUrl = "https://example.test/Demo", Port = 7000 };
        await _store.SaveSettingsAsync(settings);
        await _store.UpsertWorkItemsAsync([Item(1)], [new WorkItemLink(1, 2, LinkTypes.Related)]);
        await _store.ReplaceRevisionsAsync(1, [Rev(1, 1)]);
        await _store.UpsertPeopleAsync([("dev-a@example.test", "Developer A")]);
        await _store.SaveReviewAsync(Decision(500));
        await _store.AddNoteAsync(new DateOnly(2026, 3, 2), "note");
        await _store.AddScanRunAsync(new ScanRun(0, ScanKind.Regular, T0, T0, ScanResult.Succeeded, 1, 1, null, null));
        await _store.SaveScanStateAsync(new ScanState(new DateOnly(2026, 3, 1), null, null, true, null));
        await _store.SaveSpotCheckSamplesAsync([new SpotCheckSample(500, "rule", 10, T0)]);

        await _store.ResetDataAsync();

        var snap = await _store.LoadSnapshotAsync(settings);
        Assert.Empty(snap.Items);
        Assert.Empty(snap.LinksBySource);
        Assert.Empty(snap.RevisionsByItem);
        Assert.Empty(snap.Reviews);
        Assert.Empty(await _store.GetPeopleAsync());
        Assert.Empty(await _store.GetNotesAsync());
        Assert.Empty(await _store.GetRecentScanRunsAsync(10));
        Assert.Empty(await _store.GetReviewLogAsync());
        Assert.Null(await _store.GetSpotCheckSampleAsync(500));
        Assert.Equal(new ScanState(null, null, null, false, null), await _store.GetScanStateAsync());
        Assert.Equivalent(settings, await _store.GetSettingsAsync());
    }

    [Fact]
    public async Task UpsertWorkItems_ReplacesLinksOfThatSource()
    {
        await _store.UpsertWorkItemsAsync([Item(1)],
            [new WorkItemLink(1, 2, LinkTypes.Related), new WorkItemLink(1, 3, LinkTypes.Related)]);
        await _store.UpsertWorkItemsAsync([Item(1, 2)], [new WorkItemLink(1, 4, LinkTypes.Related)]);

        var snap = await _store.LoadSnapshotAsync(new TrackerSettings());
        var link = Assert.Single(snap.LinksBySource[1]);
        Assert.Equal(4, link.TargetId);
    }

    [Fact]
    public async Task ReplaceRevisions_AndStoredRevs()
    {
        await _store.ReplaceRevisionsAsync(7, [Rev(7, 1), Rev(7, 2), Rev(7, 3)]);
        Assert.Equal(3, (await _store.GetStoredRevsAsync())[7]);

        await _store.UpsertWorkItemsAsync([Item(8)], []);
        Assert.Equal(0, (await _store.GetStoredRevsAsync())[8]);
        Assert.Contains(8, await _store.GetKnownIdsAsync());

        var snap = await _store.LoadSnapshotAsync(new TrackerSettings());
        Assert.Equal(Rev(7, 2), snap.RevisionsByItem[7].Single(r => r.Rev == 2));
    }

    [Fact]
    public async Task UpsertPeople_NeverTouchesFlags()
    {
        await _store.UpsertPeopleAsync([("dev-a", "Developer A")]);
        await _store.SetPersonFlagsAsync("dev-a", true, false, true);
        await _store.UpsertPeopleAsync([("dev-a", "Developer Alpha")]);

        var p = Assert.Single(await _store.GetPeopleAsync());
        Assert.Equal("Developer Alpha", p.DisplayName);
        Assert.True(p.IsDeveloper);
        Assert.False(p.IsActive);
        Assert.True(p.IsMe);
    }

    [Fact]
    public async Task SetPersonFlags_IsMeIsExclusive()
    {
        await _store.UpsertPeopleAsync([("dev-a", "Developer A"), ("dev-b", "Developer B")]);
        await _store.SetPersonFlagsAsync("dev-a", true, true, true);
        await _store.SetPersonFlagsAsync("dev-b", true, true, true);

        var people = await _store.GetPeopleAsync();
        Assert.Equal(["dev-b"], people.Where(p => p.IsMe).Select(p => p.Key));
    }

    [Fact]
    public async Task GetCalendar_BuildsFromStoredIterationsUnderTheRoot()
    {
        await _store.ReplaceIterationsAsync(
        [
            new IterationNode(1, "Demo\\Teams\\A\\Sprint 1", "Sprint 1", new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 16)),
            new IterationNode(2, "Demo\\Teams\\B\\Sprint 1", "Sprint 1", new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 16)),
        ]);

        var calendar = await _store.GetCalendarAsync(new TrackerSettings { IterationRootPath = "Demo\\Teams\\A" });

        Assert.Equal(1, Assert.Single(calendar.Sprints).IterationId);
    }

    [Fact]
    public async Task LoadSnapshot_BuildsCalendarAndDeveloperSet()
    {
        await _store.ReplaceIterationsAsync(
        [
            new IterationNode(1, "Demo\\Teams\\A\\Sprint 1", "Sprint 1", new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 16)),
            new IterationNode(2, "Demo\\Teams\\B\\Sprint 1", "Sprint 1", new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 16)),
        ]);
        await _store.UpsertPeopleAsync([("dev-a", "Developer A"), ("dev-b", "Developer B")]);
        await _store.SetPersonFlagsAsync("dev-a", true, true, false);
        await _store.UpsertWorkItemsAsync([Item(1)], [new WorkItemLink(1, 2, LinkTypes.Related)]);
        await _store.ReplaceRevisionsAsync(1, [Rev(1, 1)]);
        await _store.SaveReviewAsync(Decision(500));

        var snap = await _store.LoadSnapshotAsync(new TrackerSettings { IterationRootPath = "Demo\\Teams\\A" });

        var sprint = Assert.Single(snap.Calendar.Sprints);
        Assert.Equal(1, sprint.IterationId);
        Assert.Equal(["dev-a"], snap.DeveloperKeys);
        Assert.Single(snap.Items);
        Assert.Single(snap.LinksBySource[1]);
        Assert.Single(snap.RevisionsByItem[1]);
        Assert.Equivalent(Decision(500), snap.Reviews[500]);
    }

    [Fact]
    public async Task ReplaceAttributions_KeepsReviews()
    {
        await _store.SaveReviewAsync(Decision(500));
        var first = new Attribution(1, AttributionStatus.NeedsReview, null, null, ReviewReason.SeveralCandidates,
            null, false, null, []);
        var second = new Attribution(2, AttributionStatus.Attributed, AttributionMethod.Rule, "SameParent", null,
            null, true, 5,
            [new AttributionShare(2, 10, "dev-a", 5, 0.5, 3), new AttributionShare(2, 11, "dev-b", null, 0.5, null)]);
        var third = new Attribution(3, AttributionStatus.OutOfScope, null, null, null, OutOfScopeReason.Gone,
            false, null, []);

        await _store.ReplaceAttributionsAsync([first]);
        await _store.ReplaceAttributionsAsync([second, third]);

        Assert.Equivalent(new[] { second, third }, await _store.GetAttributionsAsync(), strict: true);
        Assert.Equivalent(Decision(500), Assert.Single(await _store.GetReviewsAsync()));
    }

    [Fact]
    public async Task Reviews_AreAppendOnly_LatestIsEffective()
    {
        var first = Decision(500, ReviewOutcome.Attribute, "SameParent", 10);
        var second = Decision(500, ReviewOutcome.NoDeveloperCause);
        await _store.SaveReviewAsync(first);
        await _store.SaveReviewAsync(second);

        Assert.Equivalent(second, Assert.Single(await _store.GetReviewsAsync()));
        var log = await _store.GetReviewLogAsync();
        Assert.Equal(2, log.Count);
        Assert.Equivalent(first, log[0]);
        Assert.Equal("SameParent", log[0].SpotCheckRule);
        Assert.Equal(10, log[0].SpotCheckPickItemId);
        Assert.Equal(first.CandidateSnapshotJson, log[0].CandidateSnapshotJson);
        Assert.Equivalent(second, log[1]);
    }

    [Fact]
    public async Task SpotCheckSamples_SaveGetDelete()
    {
        await _store.SaveSpotCheckSamplesAsync([new SpotCheckSample(500, "A", 10, T0)]);
        var second = new SpotCheckSample(500, "B", 11, T0.AddDays(1));
        await _store.SaveSpotCheckSamplesAsync([second]);

        Assert.Equal(second, await _store.GetSpotCheckSampleAsync(500));
        await _store.DeleteSpotCheckSampleAsync(500);
        Assert.Null(await _store.GetSpotCheckSampleAsync(500));
    }

    [Fact]
    public async Task ReplaceRevisions_FailedInsert_KeepsOldRevisions()
    {
        await _store.ReplaceRevisionsAsync(7, [Rev(7, 1), Rev(7, 2), Rev(7, 3)]);

        await Assert.ThrowsAnyAsync<Exception>(() => _store.ReplaceRevisionsAsync(7, [Rev(7, 5), Rev(7, 5)]));

        Assert.Equal(3, (await _store.GetStoredRevsAsync())[7]);
        var snap = await _store.LoadSnapshotAsync(new TrackerSettings());
        Assert.Equal([1, 2, 3], snap.RevisionsByItem[7].Select(r => r.Rev));
    }

    [Fact]
    public async Task ReplaceIterations_FailedInsert_KeepsOldIterations()
    {
        var old = new IterationNode(1, "Demo\\Sprint 1", "Sprint 1", new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 16));
        await _store.ReplaceIterationsAsync([old]);

        await Assert.ThrowsAnyAsync<Exception>(() => _store.ReplaceIterationsAsync([old with { Id = 2 }, old with { Id = 2 }]));

        var snap = await _store.LoadSnapshotAsync(new TrackerSettings { IterationRootPath = "Demo" });
        Assert.Equal(1, Assert.Single(snap.Calendar.Sprints).IterationId);
    }

    [Fact]
    public async Task ReplaceAttributions_FailedInsert_KeepsOldAttributions()
    {
        var old = new Attribution(1, AttributionStatus.Attributed, AttributionMethod.Rule, "SameParent", null, null,
            false, null, [new AttributionShare(1, 10, "dev-a", 5, 1, 2)]);
        await _store.ReplaceAttributionsAsync([old]);
        var dup = new Attribution(2, AttributionStatus.NeedsReview, null, null, ReviewReason.NoRelatedStory, null,
            false, null, []);

        await Assert.ThrowsAnyAsync<Exception>(() => _store.ReplaceAttributionsAsync([dup, dup]));

        Assert.Equivalent(new[] { old }, await _store.GetAttributionsAsync(), strict: true);
    }

    [Fact]
    public async Task Migrate_CreatesSchemaOnEmptyFile()
    {
        var options = new DbContextOptionsBuilder<TrackerDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_dir, "fresh.db")}").Options;
        var store = new TrackerStore(new TestFactory(options));

        await store.MigrateAsync();

        Assert.Equivalent(new TrackerSettings(), await store.GetSettingsAsync());
    }

    [Fact]
    public async Task Notes_AddListDelete()
    {
        var a = await _store.AddNoteAsync(new DateOnly(2026, 3, 1), "one");
        var b = await _store.AddNoteAsync(new DateOnly(2026, 3, 2), "two");
        Assert.NotEqual(a.Id, b.Id);

        await _store.DeleteNoteAsync(a.Id);

        Assert.Equal([b], await _store.GetNotesAsync());
    }

    [Fact]
    public async Task ScanRuns_RecentFirst()
    {
        ScanRun Run(int day) => new(0, ScanKind.Regular, T0.AddDays(day), T0.AddDays(day).AddMinutes(1),
            ScanResult.Succeeded, day, day * 2, null, "d");
        await _store.AddScanRunAsync(Run(1));
        var second = await _store.AddScanRunAsync(Run(2));
        var third = await _store.AddScanRunAsync(Run(3));
        Assert.True(third.Id > 0);

        var recent = await _store.GetRecentScanRunsAsync(2);

        Assert.Equal([third, second], recent);
    }

    [Fact]
    public async Task ScanState_RoundTrip()
    {
        Assert.Equal(new ScanState(null, null, null, false, null), await _store.GetScanStateAsync());

        var state = new ScanState(new DateOnly(2026, 3, 1), new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1), true,
            new DateOnly(2026, 2, 20));
        await _store.SaveScanStateAsync(state);

        Assert.Equal(state, await _store.GetScanStateAsync());
    }

    [Fact]
    public async Task TypeStates_AreDistinctPairsOfItemsAndTheirRevisions()
    {
        var story = Item(3, state: "New");
        story.Type = "User Story";
        await _store.UpsertWorkItemsAsync([Item(1, state: "Closed"), Item(2, state: "Closed"), story], []);
        await _store.ReplaceRevisionsAsync(1,
        [
            Rev(1, 1) with { State = "New" }, Rev(1, 2) with { State = "closed" }, Rev(1, 3) with { State = "Closed" },
        ]);
        await _store.ReplaceRevisionsAsync(3, [Rev(3, 1) with { State = "Retired Coding" }, Rev(3, 2) with { State = "New" }]);
        // A revision whose item is not stored has no type, so it is left out.
        await _store.ReplaceRevisionsAsync(99, [Rev(99, 1) with { State = "Orphan" }]);

        var pairs = await _store.GetTypeStatesAsync();

        // The store promises no order, so the pairs are sorted here. Matching is ordinal: "closed" and "Closed" are two.
        Assert.Equal(
            [("Bug", "Closed"), ("Bug", "New"), ("Bug", "closed"), ("User Story", "Retired Coding"), ("User Story", "New")],
            pairs.OrderBy(p => p.Type, StringComparer.Ordinal).ThenBy(p => p.State, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task HasWorkItems_IsTrueOnceAnItemIsStored()
    {
        Assert.False(await _store.HasWorkItemsAsync());

        await _store.UpsertWorkItemsAsync([Item(1)], []);

        Assert.True(await _store.HasWorkItemsAsync());
    }
}
