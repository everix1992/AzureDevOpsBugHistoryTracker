using System.Net;
using BugTracker.Ado;
using BugTracker.App.Scanning;
using BugTracker.Core.Model;
using BugTracker.Data;
using Microsoft.Extensions.Logging;
using static BugTracker.App.Tests.ScannerFixture;

namespace BugTracker.App.Tests;

public sealed class ScannerTests
{
    private const string WorkItemType = "System.WorkItemType";
    private const string TeamProject = "System.TeamProject";

    private sealed class HttpFactory(HttpMessageHandler handler) : IAdoClientFactory
    {
        public IAdoClient Create() => Create("https://dev.azure.com/demo-org/Demo", "test-pat", 600);

        public IAdoClient Create(string projectUrl, string pat, int maxRequestsPerMinute)
            => new AdoHttpClient(new HttpClient(handler), projectUrl, pat, maxRequestsPerMinute);
    }

    private sealed class AnswerAll(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status)
                { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, exception));
    }

    // Feature 10 holds story 100 (dev-a) and bug 500, created today, which relates to 100.
    private static void AddTodaysBugAndStory(ScannerFixture f)
    {
        f.AddFeature(10);
        f.AddStory(100, parent: 10, created: f.TodayAt(8), developer: DevA);
        f.AddBug(500, created: f.TodayAt(10), parent: 10, related: [100]);
    }

    // Feature 10 holds story 100 (dev-a) and bug 500, attributed to 100 by the single-related-story rule. The bug last
    // changed three days ago (inside the pre-saved watermark's window, but outside the next day's), so on the next day
    // only the reconcile re-reads it.
    private static async Task<ScannerFixture> ScannedAttributedBugAsync(Func<ScannerFixture, Task>? arrange = null)
    {
        var f = await CreateAsync();
        await f.SetWatermarkAsync(f.Today.AddDays(-7));
        f.AddFeature(10);
        f.AddStory(100, parent: 10, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.DaysAgo(3), parent: 10, related: [100]);
        if (arrange is not null) await arrange(f);

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Succeeded, run.Result);
        Assert.Equal(AttributionStatus.Attributed, (await f.AttributionOfAsync(500)).Status);
        return f;
    }

    private static int[] BugIds(IReadOnlyDictionary<int, WorkItem> items)
        => items.Values.Where(i => i.Type == BugType).Select(i => i.Id).Order().ToArray();

    private static List<(string Developer, double Weight)> Shares(Attribution a)
        => a.Shares.Select(s => (s.DeveloperKey, s.Weight)).ToList();

    [Fact]
    public async Task FirstScan_StoresBugStoryAndAttribution()
    {
        using var f = await CreateAsync();
        AddTodaysBugAndStory(f);

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Succeeded, run.Result);
        var attribution = Assert.Single(await f.Store.GetAttributionsAsync());
        Assert.Equal((500, AttributionStatus.Attributed), (attribution.BugId, attribution.Status));
        var share = Assert.Single(attribution.Shares);
        Assert.Equal((100, DevA, 1.0), (share.CauseItemId, share.DeveloperKey, share.Weight));
        Assert.Equal(f.Today, (await f.Store.GetScanStateAsync()).Watermark);
    }

    [Fact]
    public async Task OldBugChangedToday_IsStoredButOutOfScope()
    {
        using var f = await CreateAsync();
        f.AddStory(100, parent: null, created: "2025-02-01", developer: DevA, finished: "2025-02-20");
        f.AddBug(500, created: f.DaysAgo(365), related: [100]);
        f.Touch(500, f.TodayAt(9));

        await f.Scanner.RunRegularAsync(default);

        var items = await f.StoredItemsAsync();
        Assert.True(items.ContainsKey(500));
        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.BeforeStartDate),
            (attribution.Status, attribution.OutOfScopeReason));
        Assert.False(items.ContainsKey(100));
        Assert.DoesNotContain(100, f.Factory.RequestedItemIds);
        Assert.DoesNotContain("GetRevisions:100", f.Ado.Calls);
    }

    [Fact]
    public async Task Reconcile_PicksUpSilentLinkChange()
    {
        using var f = await CreateAsync();
        await f.SetWatermarkAsync(f.Today.AddDays(-7));
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        // Changed three days ago: outside the next day's change window, so only the reconcile can see the new link.
        f.AddBug(500, created: f.DaysAgo(3));
        await f.Scanner.RunRegularAsync(default);
        var before = await f.AttributionOfAsync(500);

        f.AddRelated(500, 100);
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(AttributionStatus.NeedsReview, before.Status);
        Assert.Equal(AttributionStatus.Attributed, (await f.AttributionOfAsync(500)).Status);
    }

    [Fact]
    public async Task Reconcile_MarksDeletedBugGone()
    {
        using var f = await ScannedAttributedBugAsync();

        f.Remove(500);
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        Assert.True((await f.StoredItemsAsync())[500].IsGone);
        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.Gone), (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task Reconcile_MarksRetypedBugGone()
    {
        using var f = await ScannedAttributedBugAsync();

        f.SetField(500, WorkItemType, "Task");
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.Gone), (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task Reconcile_MarksMovedBugGone()
    {
        using var f = await ScannedAttributedBugAsync();

        f.SetField(500, TeamProject, "Other");
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.Gone), (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task Reconcile_RefreshesMovedFeature()
    {
        using var f = await ScannedAttributedBugAsync(async fixture =>
        {
            fixture.AddEpic(20);
            await fixture.UpdateSettingsAsync(s => s with { ExcludedAncestorIds = [20] });
        });

        f.Time.Advance(TimeSpan.FromDays(1));
        f.SetParent(10, 20, at: f.TodayAt(8));
        await f.Scanner.RunRegularAsync(default);

        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.ExcludedAncestor),
            (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task Reconcile_OnlyMarksBugsAndCausesGone()
    {
        using var f = await ScannedAttributedBugAsync();

        f.Remove(10);
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        Assert.False((await f.StoredItemsAsync())[10].IsGone);
    }

    [Fact]
    public async Task Reconcile_RunsOncePerDay()
    {
        using var f = await ScannedAttributedBugAsync();
        f.Time.Advance(TimeSpan.FromDays(1));
        f.Factory.RequestedItemIds.Clear();
        f.Ado.Calls.Clear();

        await f.Scanner.RunRegularAsync(default);
        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(1, f.Factory.RequestedItemIds.Count(id => id == 500));
        Assert.Equal(1, f.Ado.Calls.Count(c => c == "GetWorkItems"));
        Assert.Equal(f.Today, (await f.Store.GetScanStateAsync()).LastReconcile);
    }

    [Fact]
    public async Task UnknownStories_AreNotStored()
    {
        using var f = await CreateAsync();
        AddTodaysBugAndStory(f);
        f.AddFeature(11);
        f.AddStory(300, parent: 11, created: f.TodayAt(9), developer: DevB);

        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(2, f.Ado.Calls.Count(c => c == "FindChangedSince"));
        var items = await f.StoredItemsAsync();
        Assert.True(items.ContainsKey(100));
        Assert.False(items.ContainsKey(300));
        Assert.DoesNotContain(300, f.Factory.RequestedItemIds);
    }

    [Fact]
    public async Task OutOfScopeRelatedBug_IsNotExpanded()
    {
        using var f = await CreateAsync();
        f.AddStory(300, parent: null, created: "2025-05-01", developer: DevA, finished: "2025-05-20");
        f.AddBug(400, created: "2025-06-01", related: [300]);
        f.AddRevision(400, Closed, null, "2025-06-20");
        f.AddBug(500, created: f.TodayAt(10), related: [400]);

        await f.Scanner.RunRegularAsync(default);
        var firstItems = (await f.StoredItemsAsync()).Keys.Order().ToList();
        var firstAttributions = await f.Store.GetAttributionsAsync();
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        var items = await f.StoredItemsAsync();
        Assert.True(items.ContainsKey(400));
        Assert.Equal(AttributionStatus.OutOfScope, (await f.AttributionOfAsync(400)).Status);
        Assert.False(items.ContainsKey(300));
        Assert.DoesNotContain("GetRevisions:300", f.Ado.Calls);
        Assert.DoesNotContain(300, f.Factory.RequestedItemIds);
        Assert.Equal(firstItems, items.Keys.Order().ToList());
        Assert.Equivalent(firstAttributions, await f.Store.GetAttributionsAsync());
    }

    [Fact]
    public async Task LateLink_IsPickedUpOnNextScan()
    {
        using var f = await CreateAsync();
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9));
        await f.Scanner.RunRegularAsync(default);
        var before = await f.AttributionOfAsync(500);

        f.AddRelated(500, 100);
        f.Touch(500, f.TodayAt(11));
        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(AttributionStatus.NeedsReview, before.Status);
        Assert.Equal(AttributionStatus.Attributed, (await f.AttributionOfAsync(500)).Status);
    }

    [Fact]
    public async Task Revisions_FetchedOnlyWhenBehind()
    {
        using var f = await CreateAsync();
        AddTodaysBugAndStory(f);

        await f.Scanner.RunRegularAsync(default);
        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(1, f.Ado.Calls.Count(c => c == "GetRevisions:100"));
    }

    [Fact]
    public async Task ChangedStory_RefetchesRevisions()
    {
        using var f = await CreateAsync(new DateOnly(2026, 2, 10));
        f.AddStory(100, parent: null, created: "2026-01-05", developer: DevA, finished: "2026-01-31");
        f.AddBug(500, created: "2026-02-10", related: [100]);
        await f.Scanner.RunRegularAsync(default);

        f.AddRevision(100, Coding, DevB, "2026-03-05");
        f.AddBug(501, created: "2026-03-20", related: [100]);
        f.Time.SetUtcNow(new DateTimeOffset(2026, 3, 20, 12, 0, 0, TimeSpan.Zero));
        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(2, f.Ado.Calls.Count(c => c == "GetRevisions:100"));
        Assert.Equal([(DevA, 1.0)], Shares(await f.AttributionOfAsync(500)));
        Assert.Equal([(DevA, 0.5), (DevB, 0.5)], Shares(await f.AttributionOfAsync(501)));
    }

    [Fact]
    public async Task ReviewedCause_StaysFresh()
    {
        using var f = await CreateAsync();
        f.AddStory(101, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9));
        await f.Scanner.RunRegularAsync(default);
        await f.Scanner.EnsureLoadedAsync([101], default);
        await f.Store.SaveReviewAsync(new ReviewDecision(500, ReviewOutcome.Attribute, [new ReviewChoice(101, null)],
            f.Time.GetUtcNow().UtcDateTime, "{}"));
        var loadedRevs = (await f.Store.GetStoredRevsAsync())[101];

        f.AddRevision(101, Closed, DevA, f.TodayAt(11));
        f.Ado.Calls.Clear();
        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(3, loadedRevs);
        Assert.Contains("GetRevisions:101", f.Ado.Calls);
        Assert.Equal(4, (await f.Store.GetStoredRevsAsync())[101]);
        Assert.Equal(AttributionMethod.Review, (await f.AttributionOfAsync(500)).Method);
    }

    [Fact]
    public async Task Reconcile_MarksRetypedCauseGone()
    {
        using var f = await ScannedAttributedBugAsync();

        f.SetField(100, WorkItemType, "Task");
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        Assert.True((await f.StoredItemsAsync())[100].IsGone);
        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.NeedsReview, ReviewReason.NoRelatedStory),
            (attribution.Status, attribution.ReviewReason));
    }

    [Fact]
    public async Task NeedsReviewBug_GetsSiblingsStored()
    {
        using var f = await CreateAsync();
        f.AddFeature(10);
        f.AddStory(101, parent: 10, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddStory(102, parent: 10, created: f.DaysAgo(20), developer: DevB, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), parent: 10);

        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(AttributionStatus.NeedsReview, (await f.AttributionOfAsync(500)).Status);
        var items = await f.StoredItemsAsync();
        var revs = await f.Store.GetStoredRevsAsync();
        Assert.All(new[] { 101, 102 }, id =>
        {
            Assert.True(items.ContainsKey(id));
            Assert.Equal(3, revs[id]);
        });
    }

    [Fact]
    public async Task AttributedBug_DoesNotLoadSiblings()
    {
        using var f = await CreateAsync();
        f.AddFeature(10);
        f.AddStory(101, parent: 10, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddStory(102, parent: 10, created: f.DaysAgo(20), developer: DevB, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), parent: 10, related: [101]);

        await f.Scanner.RunRegularAsync(default);

        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.Attributed, "single-related-story"), (attribution.Status, attribution.Rule));
        Assert.False((await f.StoredItemsAsync()).ContainsKey(102));
    }

    [Fact]
    public async Task ScheduleBackfill_MergesWithPending()
    {
        using var f = await CreateAsync();
        await f.Scanner.ScheduleBackfillAsync(new DateOnly(2025, 6, 1), new DateOnly(2025, 12, 31));
        await f.Scanner.RunBackfillMonthAsync(default);
        var afterJune = await f.Store.GetScanStateAsync();
        // Cancelled after June, so the check that scheduling clears the flag can fail.
        await f.Store.SaveScanStateAsync(afterJune with { BackfillCancelled = true });

        await f.Scanner.ScheduleBackfillAsync(new DateOnly(2025, 1, 1), new DateOnly(2025, 6, 30));

        Assert.Equal(new DateOnly(2025, 7, 1), afterJune.BackfillNextMonth);
        var state = await f.Store.GetScanStateAsync();
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31), false),
            (state.BackfillNextMonth, state.BackfillUntil, state.BackfillCancelled));
    }

    [Fact]
    public async Task UnreadableLinkTarget_DoesNotFailScan()
    {
        using var f = await CreateAsync();
        f.AddBug(500, created: f.TodayAt(9), related: [9999]);

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Succeeded, run.Result);
        Assert.Equal(AttributionStatus.NeedsReview, (await f.AttributionOfAsync(500)).Status);
    }

    [Fact]
    public async Task ParentChain_IsStored()
    {
        using var f = await CreateAsync();
        f.AddEpic(20);
        f.AddFeature(10, parent: 20);
        f.AddBug(500, created: f.TodayAt(9), parent: 10);

        await f.Scanner.RunRegularAsync(default);

        var items = await f.StoredItemsAsync();
        Assert.All(new[] { 500, 10, 20 }, id => Assert.True(items.ContainsKey(id)));
    }

    [Fact]
    public async Task AuthFailure_IsRecorded_AndWatermarkKept()
    {
        using var f = await CreateAsync();
        var watermark = f.Today.AddDays(-7);
        await f.SetWatermarkAsync(watermark);
        f.AddBug(500, created: f.TodayAt(9));
        f.Ado.FailWith = new AdoAuthenticationException("Sign-in required.");

        var rejected = await f.Scanner.RunRegularAsync(default);
        f.Ado.FailWith = null;
        f.Factory.CreateFailure = new AdoAuthenticationException("No PAT is stored.");
        var noPat = await f.Scanner.RunRegularAsync(default);

        Assert.Equal((ScanResult.AuthFailed, "Sign-in required."), (rejected.Result, rejected.Error));
        Assert.Equal((ScanResult.AuthFailed, "No PAT is stored."), (noPat.Result, noPat.Error));
        Assert.Equal(new ScanState(watermark, null, null, false, null), await f.Store.GetScanStateAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_MidScan_KeepsWatermark(bool malformedResponse)
    {
        using var f = await CreateAsync();
        var watermark = f.Today.AddDays(-7);
        await f.SetWatermarkAsync(watermark);
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), related: [100]);
        // KeyNotFoundException is what JsonElement.GetProperty throws on a response missing a field.
        f.Factory.RevisionsFailure = malformedResponse
            ? new KeyNotFoundException("The given key was not present in the dictionary.")
            : new AdoRequestException("Azure DevOps request failed with status 500.");

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal((ScanResult.Failed, f.Factory.RevisionsFailure.Message), (run.Result, run.Error));
        Assert.Equal(new ScanState(watermark, null, null, false, null), await f.Store.GetScanStateAsync());
    }

    [Fact]
    public async Task RelatedStoryInAnotherProject_IsStoredGoneAndNeverAttributed()
    {
        using var f = await CreateAsync();
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.SetField(100, TeamProject, "Other");
        f.AddBug(500, created: f.TodayAt(9), related: [100]);

        await f.Scanner.RunRegularAsync(default);
        var storedGone = (await f.StoredItemsAsync())[100].IsGone;
        var attribution = await f.AttributionOfAsync(500);
        var revisionCalls = f.Ado.Calls.Count(c => c == "GetRevisions:100");
        f.Factory.RequestedItemIds.Clear();
        await f.Scanner.RunRegularAsync(default);

        Assert.True(storedGone);
        Assert.Equal((AttributionStatus.NeedsReview, ReviewReason.NoRelatedStory),
            (attribution.Status, attribution.ReviewReason));
        Assert.Equal(0, revisionCalls);
        Assert.Contains(500, f.Factory.RequestedItemIds);
        Assert.DoesNotContain(100, f.Factory.RequestedItemIds);
    }

    [Fact]
    public async Task SiblingInAnotherProject_IsStoredGone()
    {
        using var f = await CreateAsync();
        f.AddFeature(10);
        f.AddStory(101, parent: 10, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.SetField(101, TeamProject, "Other");
        f.AddBug(500, created: f.TodayAt(9), parent: 10);

        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(AttributionStatus.NeedsReview, (await f.AttributionOfAsync(500)).Status);
        Assert.True((await f.StoredItemsAsync())[101].IsGone);
        Assert.DoesNotContain("GetRevisions:101", f.Ado.Calls);
    }

    [Fact]
    public async Task ChangedBugInAnotherProject_IsStoredGone()
    {
        using var f = await CreateAsync();
        f.AddBug(500, created: f.TodayAt(9));
        f.SetField(500, TeamProject, "Other");

        await f.Scanner.RunRegularAsync(default);

        Assert.True((await f.StoredItemsAsync())[500].IsGone);
        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.Gone), (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task GoneCause_IsNotRefetched()
    {
        using var f = await CreateAsync();
        await f.SetWatermarkAsync(f.Today.AddDays(-7));
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), related: [100]);
        // The first scan stores story 100 but fails before its history, so the stored history stays behind its rev.
        f.Factory.RevisionsFailure = new AdoRequestException("Azure DevOps request failed with status 500.",
            HttpStatusCode.InternalServerError);
        var interrupted = await f.Scanner.RunRegularAsync(default);
        f.Factory.RevisionsFailure = null;
        f.Remove(100);
        f.Time.Advance(TimeSpan.FromDays(1));
        f.Ado.Calls.Clear();

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Failed, interrupted.Result);
        Assert.Equal(ScanResult.Succeeded, run.Result);
        Assert.True((await f.StoredItemsAsync())[100].IsGone);
        Assert.Equal(0, (await f.Store.GetStoredRevsAsync())[100]);
        Assert.DoesNotContain("GetRevisions:100", f.Ado.Calls);
    }

    [Fact]
    public async Task RevisionsNotFound_MarksItemGoneAndScanSucceeds()
    {
        using var f = await CreateAsync();
        await f.SetWatermarkAsync(f.Today.AddDays(-7));
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddStory(101, parent: null, created: f.DaysAgo(20), developer: DevB, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), related: [100]);
        f.AddBug(501, created: f.TodayAt(9), related: [101]);
        f.Factory.RevisionsFailure = new AdoRequestException("Azure DevOps request failed with status 404.",
            HttpStatusCode.NotFound);
        f.Factory.RevisionsFailureItemId = 100;

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Succeeded, run.Result);
        Assert.Equal(f.Today, (await f.Store.GetScanStateAsync()).Watermark);
        Assert.True((await f.StoredItemsAsync())[100].IsGone);
        Assert.Equal(3, (await f.Store.GetStoredRevsAsync())[101]);
        Assert.Equal(AttributionStatus.NeedsReview, (await f.AttributionOfAsync(500)).Status);
        Assert.Equal(AttributionStatus.Attributed, (await f.AttributionOfAsync(501)).Status);
    }

    [Fact]
    public async Task RevisionsServerError_StillFailsScan()
    {
        using var f = await CreateAsync();
        var watermark = f.Today.AddDays(-7);
        await f.SetWatermarkAsync(watermark);
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddStory(101, parent: null, created: f.DaysAgo(20), developer: DevB, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), related: [100]);
        f.AddBug(501, created: f.TodayAt(9), related: [101]);
        f.Factory.RevisionsFailure = new AdoRequestException("Azure DevOps request failed with status 500.",
            HttpStatusCode.InternalServerError);
        f.Factory.RevisionsFailureItemId = 100;

        var run = await f.Scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Failed, run.Result);
        Assert.Equal(watermark, (await f.Store.GetScanStateAsync()).Watermark);
        Assert.False((await f.StoredItemsAsync())[100].IsGone);
    }

    [Fact]
    public async Task InterruptedScan_KeepsPeopleOfStoredHistories()
    {
        const string devC = "dev-c@example.test";
        using var f = await CreateAsync();
        f.AddStory(100, parent: null, created: f.DaysAgo(20), developer: devC, finished: f.DaysAgo(15));
        f.AddStory(101, parent: null, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.TodayAt(9), related: [100, 101]);
        // Histories are fetched in id order, so 100's is stored before 101's fails.
        f.Factory.RevisionsFailure = new AdoRequestException("Azure DevOps request failed with status 500.");
        f.Factory.RevisionsFailureItemId = 101;

        var failed = await f.Scanner.RunRegularAsync(default);
        f.Factory.RevisionsFailure = null;
        var retried = await f.Scanner.RunRegularAsync(default);

        Assert.Equal((ScanResult.Failed, ScanResult.Succeeded), (failed.Result, retried.Result));
        Assert.Contains(devC, (await f.Store.GetPeopleAsync()).Select(p => p.Key));
    }

    [Theory]
    [InlineData("demo")]
    [InlineData(null)]
    public async Task Reconcile_KeepsBugWhoseProjectMatchesOrIsMissing(string? project)
    {
        using var f = await ScannedAttributedBugAsync();

        if (project is null) f.RemoveField(500, TeamProject);
        else f.SetField(500, TeamProject, project);
        f.Time.Advance(TimeSpan.FromDays(1));
        await f.Scanner.RunRegularAsync(default);

        Assert.False((await f.StoredItemsAsync())[500].IsGone);
        Assert.Equal(AttributionStatus.Attributed, (await f.AttributionOfAsync(500)).Status);
    }

    [Fact]
    public async Task Cancellation_IsRecorded_AndWatermarkKept()
    {
        using var f = await CreateAsync();
        var watermark = f.Today.AddDays(-7);
        await f.SetWatermarkAsync(watermark);
        f.AddBug(500, created: f.TodayAt(9));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var run = await f.Scanner.RunRegularAsync(cancelled.Token);

        Assert.Equal(ScanResult.Cancelled, run.Result);
        Assert.Equal(new ScanState(watermark, null, null, false, null), await f.Store.GetScanStateAsync());
    }

    [Fact]
    public async Task ThrottleWaits_AreRecordedOnTheRun()
    {
        using var f = await CreateAsync();

        f.Ado.ThrottleWaits = 3;
        var throttled = await f.Scanner.RunRegularAsync(default);
        f.Ado.ThrottleWaits = 0;
        var clean = await f.Scanner.RunRegularAsync(default);
        f.Ado.ThrottleWaits = 2;
        f.Ado.FailWith = new AdoRequestException("Azure DevOps request failed with status 503.");
        var failed = await f.Scanner.RunRegularAsync(default);

        Assert.Equal("throttled 3 times", throttled.Detail);
        Assert.Null(clean.Detail);
        Assert.Equal((ScanResult.Failed, "throttled 2 times"), (failed.Result, failed.Detail));
    }

    [Fact]
    public async Task OneClientPerScan()
    {
        using var f = await CreateAsync();
        AddTodaysBugAndStory(f);

        await f.Scanner.RunRegularAsync(default);

        Assert.Equal(1, f.Factory.Created);
        Assert.Contains(500, f.Factory.RequestedItemIds);
        Assert.Contains(100, f.Factory.RequestedItemIds);
        Assert.Contains("GetRevisions:100", f.Ado.Calls);
    }

    [Fact]
    public async Task Backfill_OneMonthPerCall_ThenDone()
    {
        using var f = await CreateAsync();
        f.AddBug(501, created: "2026-01-20");
        f.AddBug(502, created: "2026-02-15");
        f.AddBug(503, created: "2026-03-05");
        await f.Scanner.ScheduleBackfillAsync(new DateOnly(2026, 1, 10), new DateOnly(2026, 3, 15));

        var storedAfterEachCall = new List<int[]>();
        for (var call = 0; call < 3; call++)
        {
            var run = await f.Scanner.RunBackfillMonthAsync(default);
            Assert.Equal((ScanKind.Backfill, ScanResult.Succeeded), (run!.Kind, run.Result));
            storedAfterEachCall.Add(BugIds(await f.StoredItemsAsync()));
        }
        var fourth = await f.Scanner.RunBackfillMonthAsync(default);

        Assert.Equal([501], storedAfterEachCall[0]);
        Assert.Equal([501, 502], storedAfterEachCall[1]);
        Assert.Equal([501, 502, 503], storedAfterEachCall[2]);
        Assert.Null(fourth);
        Assert.Equal(new ScanState(null, null, null, false, null), await f.Store.GetScanStateAsync());
    }

    [Fact]
    public async Task Backfill_ResumesAfterRestart()
    {
        using var f = await CreateAsync();
        f.AddBug(501, created: "2026-01-20");
        f.AddBug(502, created: "2026-02-15");
        f.AddBug(503, created: "2026-03-05");
        await f.Scanner.ScheduleBackfillAsync(new DateOnly(2026, 1, 10), new DateOnly(2026, 3, 15));
        await f.Scanner.RunBackfillMonthAsync(default);

        await f.NewScanner().RunBackfillMonthAsync(default);

        var stored = BugIds(await f.StoredItemsAsync());
        Assert.Equal([501, 502], stored);
        Assert.Equal(new DateOnly(2026, 3, 1), (await f.Store.GetScanStateAsync()).BackfillNextMonth);
    }

    [Fact]
    public async Task Recompute_AppliesSettingsChange()
    {
        using var f = await ScannedAttributedBugAsync();

        await f.UpdateSettingsAsync(s => s with { ExcludedAncestorIds = [10] });
        await f.Scanner.RecomputeAsync(default);

        var attribution = await f.AttributionOfAsync(500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.ExcludedAncestor),
            (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task FailedScan_RecordsAzureDevOpsMessage_AndLogsTheException()
    {
        using var f = await CreateAsync();
        var log = new ListLogger<Scanner>();
        var scanner = new Scanner(f.Store,
            new HttpFactory(new AnswerAll(HttpStatusCode.BadRequest, "{\"message\":\"VS402337: too many results\"}")),
            f.Time, log);

        var run = await scanner.RunRegularAsync(default);

        Assert.Equal(ScanResult.Failed, run.Result);
        Assert.Contains("VS402337: too many results", run.Error);
        var warning = Assert.Single(log.Entries, e => e.Level == LogLevel.Warning);
        Assert.IsType<AdoRequestException>(warning.Exception);
    }
}
