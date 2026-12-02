using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BugTracker.Core.Model;
using BugTracker.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BugTracker.App.Tests.ScannerFixture;

namespace BugTracker.App.Tests;

public sealed class ReviewEndpointsTests
{
    private const string Rule = "single-related-story";
    private const string QaKey = "qa-a@example.test";

    private static Task<ScanRun> ScanAsync(TestApp app)
        => app.Coordinator.RunExclusiveAsync(c => app.Scanner.RunRegularAsync(c), default);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> GetAsync(TestApp app, string url) => await JsonOfAsync(await app.Client.GetAsync(url));

    private static async Task<string> RawAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static List<int> Ids(JsonElement candidates)
        => candidates.EnumerateArray().Select(c => c.GetProperty("fact").GetProperty("itemId").GetInt32()).ToList();

    private static List<int> BugIds(JsonElement rows)
        => rows.EnumerateArray().Select(r => r.GetProperty("bugId").GetInt32()).ToList();

    private static List<int> SnapshotIds(JsonElement entry)
        => entry.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("itemId").GetInt32()).ToList();

    private static Task<HttpResponseMessage> PutAsync(TestApp app, int bugId, string outcome, object[]? choices = null,
        int[]? shown = null, bool? spotCheck = null)
        => app.Client.PutAsJsonAsync($"/api/review/{bugId}",
            new { outcome, choices = choices ?? [], shownItemIds = shown ?? [], spotCheck });

    private static object Choice(int itemId, string? developerKey = null) => new { itemId, developerKey };

    private static Task<HttpResponseMessage> SampleAsync(TestApp app, int take = 10)
        => app.Client.PostAsync($"/api/review/spotcheck?take={take}", null);

    private static async Task<TestApp> NewAppAsync(Action<IServiceCollection>? services = null)
    {
        var app = await TestApp.CreateAsync(configured: true, services: services);
        foreach (var key in new[] { DevA, DevB })
            await app.Store.SetPersonFlagsAsync(key, isDeveloper: true, isActive: true, isMe: false);
        return app;
    }

    private static async Task<IReadOnlyDictionary<int, WorkItem>> StoredItemsAsync(TestApp app)
        => (await app.Store.LoadSnapshotAsync(await app.Store.GetSettingsAsync())).Items;

    // Feature 10 with stories 100 (dev-a, finished 20 days ago) and 101 (dev-b, finished 5 days ago).
    private static void AddStories(TestApp app)
    {
        var f = app.Fixture;
        f.AddFeature(10);
        f.AddStory(100, parent: 10, created: f.DaysAgo(30), developer: DevA, finished: f.DaysAgo(20));
        f.AddStory(101, parent: 10, created: f.DaysAgo(30), developer: DevB, finished: f.DaysAgo(5));
    }

    // Bug 500 relates to story 100 only, so the single-related-story rule gives it to story 100.
    private static async Task AddRuleBugAsync(TestApp app, int bugId = 500)
    {
        AddStories(app);
        app.Fixture.AddBug(bugId, created: app.Fixture.TodayAt(10), parent: 10, related: [100]);
        await ScanAsync(app);
    }

    // Bug 500 relates to both stories, so it needs review (several candidates).
    private static async Task AddReviewBugAsync(TestApp app)
    {
        AddStories(app);
        app.Fixture.AddBug(500, created: app.Fixture.TodayAt(10), related: [100, 101]);
        await ScanAsync(app);
    }

    [Fact]
    public async Task List_DefaultsToNeedsReview_NewestFirst()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        AddStories(app);
        f.AddBug(500, created: f.TodayAt(8));
        f.AddBug(501, created: f.TodayAt(9));
        f.AddBug(502, created: f.TodayAt(10));
        f.AddBug(503, created: f.TodayAt(11), related: [100]);
        await ScanAsync(app);

        var list = await GetAsync(app, "/api/review");

        Assert.Equal(3, list.GetProperty("total").GetInt32());
        Assert.Equal([502, 501, 500], BugIds(list.GetProperty("items")));
        Assert.Equal([503], BugIds((await GetAsync(app, "/api/review?status=Attributed")).GetProperty("items")));
    }

    [Fact]
    public async Task List_FiltersByReasonAndFoundSprint()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        AddStories(app);
        await app.Store.SaveScanStateAsync(await app.Store.GetScanStateAsync() with { Watermark = f.Today.AddDays(-40) });
        f.AddBug(500, created: f.TodayAt(10), related: [100, 101]);
        f.AddBug(501, created: f.DaysAgo(20), related: [100, 101]);
        f.AddBug(502, created: f.TodayAt(11));
        await ScanAsync(app);

        var list = await GetAsync(app, "/api/review?reason=SeveralCandidates&foundSprintId=202603");

        var row = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(500, row.GetProperty("bugId").GetInt32());
        Assert.Equal("SeveralCandidates", row.GetProperty("reason").GetString());
        Assert.Equal(3, (await GetAsync(app, "/api/review")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task List_Mine_KeepsBugsWhereIAmACandidate()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        f.AddStory(100, null, f.DaysAgo(30), DevA, f.DaysAgo(20));
        f.AddStory(101, null, f.DaysAgo(30), DevB, f.DaysAgo(20));
        f.AddStory(102, null, f.DaysAgo(30), DevB, f.DaysAgo(20));
        f.AddStory(103, null, f.DaysAgo(30), DevB, f.DaysAgo(20));
        f.AddBug(500, created: f.TodayAt(10), related: [100, 101]);
        f.AddBug(501, created: f.TodayAt(10), related: [102, 103]);
        await app.Store.SetPersonFlagsAsync(DevA, true, true, true);
        await ScanAsync(app);

        var list = await GetAsync(app, "/api/review?mine=true");

        Assert.Equal([500], BugIds(list.GetProperty("items")));
        Assert.Equal(1, list.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task List_Mine_IncludesUnlinkedBugWithMySiblingStory()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        AddStories(app);
        f.AddBug(500, created: f.TodayAt(10), parent: 10);
        await app.Store.SetPersonFlagsAsync(DevA, true, true, true);
        await ScanAsync(app);

        var list = await GetAsync(app, "/api/review?mine=true");

        Assert.Equal([500], BugIds(list.GetProperty("items")));
    }

    [Fact]
    public async Task Gets_NeverCallAdoOrWrite()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await JsonOfAsync(await SampleAsync(app));
        app.Fixture.Ado.Calls.Clear();
        var log = (await app.Store.GetReviewLogAsync()).Count;

        await GetAsync(app, "/api/review");
        await GetAsync(app, "/api/review/500");
        await GetAsync(app, "/api/review/500?blind=true");
        await GetAsync(app, "/api/review/spotcheck/stats");
        await GetAsync(app, "/api/review/export");

        Assert.Empty(app.Fixture.Ado.Calls);
        Assert.Equal(log, (await app.Store.GetReviewLogAsync()).Count);
        Assert.NotNull(await app.Store.GetSpotCheckSampleAsync(500));
    }

    [Fact]
    public async Task Get_ReturnsCandidatesAndUrl()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        var detail = await GetAsync(app, "/api/review/500");

        Assert.EndsWith("/_workitems/edit/500", detail.GetProperty("bug").GetProperty("url").GetString());
        Assert.Equal("NeedsReview", detail.GetProperty("bug").GetProperty("status").GetString());
        Assert.Equal([100, 101], Ids(detail.GetProperty("candidates")));
        Assert.Equal("RelatedStory", detail.GetProperty("candidates")[0].GetProperty("fact").GetProperty("source").GetString());
        Assert.Equal(["Developer A"], detail.GetProperty("candidates")[0].GetProperty("developerNames")
            .EnumerateArray().Select(n => n.GetString()));
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("decision").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/api/review/999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/api/review/100")).StatusCode);
    }

    [Fact]
    public async Task PostSiblings_FetchesThemOnDemand()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        Assert.False((await StoredItemsAsync(app)).ContainsKey(101));
        Assert.Equal([100], Ids((await GetAsync(app, "/api/review/500")).GetProperty("candidates")));

        var detail = await JsonOfAsync(await app.Client.PostAsync("/api/review/500/siblings", null));

        Assert.Equal([100, 101], Ids(detail.GetProperty("candidates")));
        Assert.Equal("SiblingStory", detail.GetProperty("candidates")[1].GetProperty("fact").GetProperty("source").GetString());
        Assert.True((await StoredItemsAsync(app)).ContainsKey(101));
    }

    [Fact]
    public async Task Lookup_FetchesAndDescribes()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);
        app.Fixture.AddStory(900, null, app.Fixture.DaysAgo(40), DevB, app.Fixture.DaysAgo(30));

        var candidate = await JsonOfAsync(await app.Client.PostAsJsonAsync("/api/review/500/lookup", new { workItemId = 900 }));

        Assert.Equal("Lookup", candidate.GetProperty("fact").GetProperty("source").GetString());
        Assert.Equal(900, candidate.GetProperty("fact").GetProperty("itemId").GetInt32());
        Assert.Equal(["Developer B"], candidate.GetProperty("developerNames").EnumerateArray().Select(n => n.GetString()));
        Assert.True((await StoredItemsAsync(app)).ContainsKey(900));
    }

    [Fact]
    public async Task Lookup_UnknownId_404()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        var response = await app.Client.PostAsJsonAsync("/api/review/500/lookup", new { workItemId = 999 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Put_Attribute_StoresDecisionAndSnapshot_AndReRuns()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        var row = await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100, 101]));

        Assert.Equal("Attributed", row.GetProperty("status").GetString());
        Assert.Equal("Review", row.GetProperty("method").GetString());
        Assert.Equal(DevB, row.GetProperty("shares")[0].GetProperty("developerKey").GetString());
        var entry = Assert.Single((await GetAsync(app, "/api/review/export")).EnumerateArray());
        Assert.Equal(500, entry.GetProperty("bugId").GetInt32());
        Assert.Equal("Attribute", entry.GetProperty("outcome").GetString());
        Assert.Equal(101, entry.GetProperty("choices")[0].GetProperty("itemId").GetInt32());
        Assert.Equal([100, 101], SnapshotIds(entry));
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("spotCheckRule").ValueKind);
        Assert.Equal("Attribute", (await GetAsync(app, "/api/review/500")).GetProperty("decision").GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Put_SnapshotIsWhatWasShown_NotWhatIsCurrent()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);
        app.Fixture.AddStory(103, null, app.Fixture.DaysAgo(30), DevB, app.Fixture.DaysAgo(10));
        Assert.Equal([100, 101], Ids((await GetAsync(app, "/api/review/500")).GetProperty("candidates")));
        app.Fixture.AddRelated(500, 103);
        app.Fixture.Touch(500, app.Fixture.TodayAt(11));
        await ScanAsync(app);
        Assert.Equal([100, 101, 103], Ids((await GetAsync(app, "/api/review/500")).GetProperty("candidates")).Order());

        await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100, 101]));

        Assert.Equal([100, 101], SnapshotIds(Assert.Single((await GetAsync(app, "/api/review/export")).EnumerateArray())));
    }

    [Fact]
    public async Task Put_ChosenItemNotShown_IsAddedToTheSnapshot()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100]));

        Assert.Equal([100, 101], SnapshotIds(Assert.Single((await GetAsync(app, "/api/review/export")).EnumerateArray())));
    }

    [Fact]
    public async Task Put_RejectsUntickedDeveloperOverride()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);
        await app.Store.UpsertPeopleAsync([(QaKey, "Analyst A")]);

        var response = await PutAsync(app, 500, "Attribute", [Choice(100, QaKey)], [100]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await app.Store.GetReviewLogAsync());
    }

    [Fact]
    public async Task Put_RejectsGoneItem()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);
        await app.Store.MarkGoneAsync([100]);

        var response = await PutAsync(app, 500, "Attribute", [Choice(100)], [100]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(app, 500, "Attribute", [Choice(777)])).StatusCode);
    }

    [Fact]
    public async Task Put_RejectsDuplicateItems()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        var response = await PutAsync(app, 500, "Attribute", [Choice(100, DevA), Choice(100, DevB)], [100]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await app.Store.GetReviewLogAsync());
    }

    [Fact]
    public async Task ReReview_AppendsToTheLog()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(100)], [100, 101]));
        var row = await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100, 101]));

        Assert.Equal(DevB, row.GetProperty("shares")[0].GetProperty("developerKey").GetString());
        var export = (await GetAsync(app, "/api/review/export")).EnumerateArray().ToList();
        Assert.Equal(2, export.Count);
        Assert.All(export, e => Assert.Equal(500, e.GetProperty("bugId").GetInt32()));
        Assert.Equal(100, export[0].GetProperty("choices")[0].GetProperty("itemId").GetInt32());
    }

    [Fact]
    public async Task Put_Attribute_NeedsDeveloperWhenItemHasNone()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        f.AddStory(100, null, f.DaysAgo(30), QaKey, f.DaysAgo(20));
        f.AddBug(500, created: f.TodayAt(10), related: [100]);
        await ScanAsync(app);

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(app, 500, "Attribute", [Choice(100)], [100])).StatusCode);
        var row = await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(100, DevB)], [100]));

        Assert.Equal("Attributed", row.GetProperty("status").GetString());
        Assert.Equal(DevB, Assert.Single(row.GetProperty("shares").EnumerateArray()).GetProperty("developerKey").GetString());
    }

    [Fact]
    public async Task Put_Attribute_WithNoChoices_400()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        var response = await PutAsync(app, 500, "Attribute", [], [100]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Put_NoDeveloperCause_And_Defer()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);

        var deferred = await JsonOfAsync(await PutAsync(app, 500, "Defer", shown: [100, 101]));
        Assert.Equal("NeedsReview", deferred.GetProperty("status").GetString());
        Assert.True(deferred.GetProperty("deferred").GetBoolean());

        var none = await JsonOfAsync(await PutAsync(app, 500, "NoDeveloperCause", shown: [100, 101]));
        Assert.Equal("NoDeveloperCause", none.GetProperty("status").GetString());
        Assert.Equal("Review", none.GetProperty("method").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(app, 100, "Defer")).StatusCode);
    }

    [Fact]
    public async Task Put_CanChangeAnAutomaticAttribution()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await app.Client.PostAsync("/api/review/500/siblings", null);

        var row = await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100, 101]));

        Assert.Equal("Review", row.GetProperty("method").GetString());
        var share = Assert.Single(row.GetProperty("shares").EnumerateArray());
        Assert.Equal(101, share.GetProperty("causeItemId").GetInt32());
        Assert.Equal(DevB, share.GetProperty("developerKey").GetString());
    }

    [Fact]
    public async Task SpotCheck_SamplesOnlyUnreviewedRuleAttributions()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        AddStories(app);
        f.AddStory(102, null, f.DaysAgo(30), DevA, f.DaysAgo(20));
        f.AddBug(500, created: f.TodayAt(10), related: [100]);
        f.AddBug(501, created: f.TodayAt(10), related: [101]);
        f.AddBug(502, created: f.TodayAt(10), related: [102]);
        f.AddBug(510, created: f.TodayAt(10));
        f.AddBug(511, created: f.TodayAt(10));
        await ScanAsync(app);
        await JsonOfAsync(await PutAsync(app, 502, "Attribute", [Choice(102)], [102]));

        var rows = await JsonOfAsync(await SampleAsync(app));

        Assert.Equal([500, 501], BugIds(rows).Order());
        Assert.Equal(Rule, (await app.Store.GetSpotCheckSampleAsync(500))!.Rule);
        Assert.Equal(101, (await app.Store.GetSpotCheckSampleAsync(501))!.PickItemId);
        Assert.Null(await app.Store.GetSpotCheckSampleAsync(502));
    }

    [Fact]
    public async Task SpotCheck_TakeIsCapped_AndRandomnessIsInjected()
    {
        await using var app = await NewAppAsync(s => s.AddSingleton<Random>(new FirstRandom()));
        var f = app.Fixture;
        AddStories(app);
        for (var id = 500; id < 505; id++)
            f.AddBug(id, created: f.TodayAt(10), related: [100]);
        await ScanAsync(app);

        var rows = await JsonOfAsync(await SampleAsync(app, take: 2));

        Assert.Equal([500, 501], BugIds(rows));
        Assert.Equal(5, (await JsonOfAsync(await SampleAsync(app, take: 500))).GetArrayLength());
    }

    [Fact]
    public async Task SpotCheck_RowsAreBlind()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);

        var raw = await RawAsync(await SampleAsync(app));

        Assert.DoesNotContain(Rule, raw);
        Assert.DoesNotContain("Attributed", raw);
        var row = Assert.Single(JsonDocument.Parse(raw).RootElement.EnumerateArray());
        Assert.Equal("SpotCheck", row.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("rule").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("method").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("reason").ValueKind);
        Assert.Empty(row.GetProperty("shares").EnumerateArray());
        Assert.False(row.GetProperty("deferred").GetBoolean());
    }

    [Fact]
    public async Task SpotCheck_BlindGet_HidesSourcesAndOrdersByDevFinish()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        f.AddFeature(10);
        f.AddFeature(11);
        f.AddStory(100, parent: 11, created: f.DaysAgo(50), developer: DevA, finished: f.DaysAgo(30));
        f.AddStory(101, parent: 10, created: f.DaysAgo(50), developer: DevB, finished: f.DaysAgo(5));
        f.AddBug(500, created: f.TodayAt(10), parent: 10, related: [100]);
        await ScanAsync(app);
        await JsonOfAsync(await SampleAsync(app));

        var raw = await RawAsync(await app.Client.GetAsync("/api/review/500?blind=true"));

        var detail = JsonDocument.Parse(raw).RootElement;
        var candidates = detail.GetProperty("candidates").EnumerateArray().ToList();
        Assert.Equal([101, 100], candidates.Select(c => c.GetProperty("itemId").GetInt32()));
        foreach (var banned in new[] { "source", "sameParentAsBug", "createdBeforeBug" })
            Assert.DoesNotContain(banned, raw, StringComparison.OrdinalIgnoreCase);
        var shape = candidates.Select(c => string.Join(",", c.EnumerateObject().Select(p => p.Name).Order())).Distinct();
        Assert.Single(shape);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("decision").ValueKind);
        Assert.Equal("SpotCheck", detail.GetProperty("bug").GetProperty("status").GetString());
        Assert.DoesNotContain(Rule, raw);
        Assert.DoesNotContain("Related", raw);
        Assert.DoesNotContain("Sibling", raw);
    }

    [Fact]
    public async Task SpotCheck_BlindGet_TiesBreakByItemId_WhateverTheSource()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        f.AddFeature(10);
        f.AddFeature(11);
        f.AddStory(105, parent: 11, created: f.DaysAgo(50), developer: DevA, finished: f.DaysAgo(5));
        f.AddStory(101, parent: 10, created: f.DaysAgo(50), developer: DevB, finished: f.DaysAgo(5));
        f.AddBug(500, created: f.TodayAt(10), parent: 10, related: [105]);
        await ScanAsync(app);
        await JsonOfAsync(await SampleAsync(app));

        var detail = await GetAsync(app, "/api/review/500?blind=true");

        Assert.Equal([101, 105], detail.GetProperty("candidates").EnumerateArray()
            .Select(c => c.GetProperty("itemId").GetInt32()));
    }

    [Fact]
    public async Task SpotCheck_Put_RecordsRuleAndPick()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await JsonOfAsync(await SampleAsync(app));

        await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(100)], [100, 101], spotCheck: true));

        var entry = Assert.Single((await GetAsync(app, "/api/review/export")).EnumerateArray());
        Assert.Equal(Rule, entry.GetProperty("spotCheckRule").GetString());
        Assert.Equal(100, entry.GetProperty("spotCheckPickItemId").GetInt32());
        var stat = Assert.Single((await GetAsync(app, "/api/review/spotcheck/stats")).EnumerateArray());
        Assert.Equal(Rule, stat.GetProperty("rule").GetString());
        Assert.Equal(1, stat.GetProperty("checked").GetInt32());
        Assert.Equal(1, stat.GetProperty("agreed").GetInt32());
        Assert.Null(await app.Store.GetSpotCheckSampleAsync(500));
    }

    [Fact]
    public async Task SpotCheck_Disagreement_CountsAsNotAgreed()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await JsonOfAsync(await SampleAsync(app));

        var row = await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100, 101], spotCheck: true));

        Assert.Equal(101, row.GetProperty("shares")[0].GetProperty("causeItemId").GetInt32());
        var stat = Assert.Single((await GetAsync(app, "/api/review/spotcheck/stats")).EnumerateArray());
        Assert.Equal(1, stat.GetProperty("checked").GetInt32());
        Assert.Equal(0, stat.GetProperty("agreed").GetInt32());
    }

    [Fact]
    public async Task SpotCheck_Put_FailedRecompute_IsNotCountedTwice()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await JsonOfAsync(await SampleAsync(app));
        var db = app.Services.GetRequiredService<IDbContextFactory<TrackerDbContext>>();
        await using (var context = await db.CreateDbContextAsync())
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_attributions BEFORE INSERT ON Attributions BEGIN SELECT RAISE(ABORT, 'recompute fails'); END;");

        // The test server hands the endpoint's exception to the caller rather than answering 500.
        await Assert.ThrowsAsync<DbUpdateException>(
            () => PutAsync(app, 500, "Attribute", [Choice(100)], [100], spotCheck: true));
        await using (var context = await db.CreateDbContextAsync())
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_attributions;");

        var retry = await PutAsync(app, 500, "Attribute", [Choice(100)], [100], spotCheck: true);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Single(await app.Store.GetReviewLogAsync());
        Assert.Null(await app.Store.GetSpotCheckSampleAsync(500));
    }

    [Fact]
    public async Task SpotCheck_Put_OnUnsampledBug_409()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);

        var response = await PutAsync(app, 500, "Attribute", [Choice(100)], [100], spotCheck: true);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await app.Store.GetReviewLogAsync());
    }

    [Fact]
    public async Task SpotCheck_Put_AfterAttributionChanged_409()
    {
        await using var app = await NewAppAsync();
        var f = app.Fixture;
        f.AddFeature(10);
        f.AddFeature(11);
        f.AddStory(100, parent: 11, created: f.DaysAgo(30), developer: DevA, finished: f.DaysAgo(20));
        f.AddStory(103, parent: 10, created: f.DaysAgo(30), developer: DevB, finished: f.DaysAgo(10));
        f.AddBug(500, created: f.TodayAt(10), parent: 10, related: [100]);
        await ScanAsync(app);
        await JsonOfAsync(await SampleAsync(app));
        Assert.Equal(100, (await app.Store.GetSpotCheckSampleAsync(500))!.PickItemId);
        f.AddRelated(500, 103);
        f.Touch(500, f.TodayAt(11));
        await ScanAsync(app);
        Assert.Equal(103, (await app.Store.GetAttributionsAsync()).Single(a => a.BugId == 500).Shares.Single().CauseItemId);

        var response = await PutAsync(app, 500, "Attribute", [Choice(100)], [100], spotCheck: true);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await app.Store.GetReviewLogAsync());
        Assert.Null(await app.Store.GetSpotCheckSampleAsync(500));
    }

    [Fact]
    public async Task SpotCheck_Defer_400()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await JsonOfAsync(await SampleAsync(app));

        var response = await PutAsync(app, 500, "Defer", shown: [100], spotCheck: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await app.Store.GetReviewLogAsync());
        Assert.Equal([500], BugIds(await JsonOfAsync(await SampleAsync(app))));
    }

    [Fact]
    public async Task SpotCheck_BlindGet_UnsampledBug_404()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);

        var response = await app.Client.GetAsync("/api/review/500?blind=true");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ReReview_KeepsSpotCheckStats()
    {
        await using var app = await NewAppAsync();
        await AddRuleBugAsync(app);
        await JsonOfAsync(await SampleAsync(app));
        await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(100)], [100], spotCheck: true));

        await JsonOfAsync(await PutAsync(app, 500, "Attribute", [Choice(101)], [100, 101]));

        var stat = Assert.Single((await GetAsync(app, "/api/review/spotcheck/stats")).EnumerateArray());
        Assert.Equal(1, stat.GetProperty("checked").GetInt32());
        Assert.Equal(1, stat.GetProperty("agreed").GetInt32());
        Assert.Equal(2, (await GetAsync(app, "/api/review/export")).GetArrayLength());
    }

    [Fact]
    public async Task Writes_WaitForTheScanGate()
    {
        await using var app = await NewAppAsync();
        await AddReviewBugAsync(app);
        var held = new TaskCompletionSource();
        var inside = new TaskCompletionSource();
        var hold = app.Coordinator.RunExclusiveAsync(async _ =>
        {
            inside.SetResult();
            await held.Task;
            return true;
        }, default);
        await inside.Task;

        var put = PutAsync(app, 500, "Attribute", [Choice(100)], [100]);
        var siblings = app.Client.PostAsync("/api/review/500/siblings", null);
        var lookup = app.Client.PostAsJsonAsync("/api/review/500/lookup", new { workItemId = 100 });
        var sample = SampleAsync(app);
        await Task.Delay(300);

        Assert.False(put.IsCompleted);
        Assert.False(siblings.IsCompleted);
        Assert.False(lookup.IsCompleted);
        Assert.False(sample.IsCompleted);
        held.SetResult();
        await hold;
        foreach (var request in new[] { put, siblings, lookup, sample })
            Assert.Equal(HttpStatusCode.OK, (await request.WaitAsync(TimeSpan.FromSeconds(30))).StatusCode);
    }

    /// <summary>Always takes the first of the range, so a sample is the first bugs in id order.</summary>
    private sealed class FirstRandom : Random
    {
        public override int Next(int minValue, int maxValue) => minValue;
    }
}
