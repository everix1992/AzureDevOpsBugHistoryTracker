using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static BugTracker.App.Tests.ScannerFixture;

namespace BugTracker.App.Tests;

public sealed class MetricsEndpointsTests
{
    private static Task ScanAsync(TestApp app)
        => app.Coordinator.RunExclusiveAsync(c => app.Scanner.RunRegularAsync(c), default);

    private static async Task<JsonElement> GetAsync(TestApp app, string url)
    {
        var response = await app.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    // Feature 10 holds story 100 (dev-a, finished 13 days ago) and bug 500, created 3 days ago, so the bug is
    // attributed to dev-a by the single-related-story rule with a lag of 10 days.
    private static async Task<TestApp> ScannedAppAsync()
    {
        var app = await TestApp.CreateAsync(configured: true);
        foreach (var key in new[] { DevA, DevB })
            await app.Store.SetPersonFlagsAsync(key, isDeveloper: true, isActive: true, isMe: false);
        var f = app.Fixture;
        await app.Store.SaveScanStateAsync(await app.Store.GetScanStateAsync() with { Watermark = f.Today.AddDays(-40) });
        f.AddFeature(10);
        f.AddStory(100, parent: 10, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(13));
        f.AddBug(500, created: f.DaysAgo(3), parent: 10, related: [100]);
        await ScanAsync(app);
        return app;
    }

    private static double BugsOf(JsonElement result, string developerKey)
        => result.GetProperty("series").EnumerateArray()
            .Where(s => s.GetProperty("developerKey").GetString() == developerKey)
            .SelectMany(s => s.GetProperty("points").EnumerateArray())
            .Sum(p => p.GetProperty("bugs").GetDouble());

    [Fact]
    public async Task Metrics_EmptyApp_ReturnsEmptyLists()
    {
        await using var app = await TestApp.CreateAsync();

        var result = await GetAsync(app, "/api/metrics");

        foreach (var list in new[] { "sprints", "series", "comparison", "coverage" })
            Assert.Equal(0, result.GetProperty(list).GetArrayLength());
    }

    [Fact]
    public async Task Metrics_ReflectsScannedData()
    {
        await using var app = await ScannedAppAsync();
        var attribution = (await app.Store.GetAttributionsAsync()).Single();
        var sprintId = Assert.Single(attribution.Shares).SprintIterationId;
        var foundSprintId = attribution.FoundSprintIterationId;

        var result = await GetAsync(app, "/api/metrics");

        var series = result.GetProperty("series").EnumerateArray()
            .Single(s => s.GetProperty("developerKey").GetString() == DevA);
        var point = series.GetProperty("points").EnumerateArray()
            .Single(p => p.GetProperty("sprintId").GetInt32() == sprintId);
        Assert.Equal(1, point.GetProperty("bugs").GetDouble());
        var coverage = result.GetProperty("coverage").EnumerateArray()
            .Single(c => c.GetProperty("sprintId").GetInt32() == foundSprintId);
        Assert.Equal(1, coverage.GetProperty("attributed").GetInt32());
    }

    [Fact]
    public async Task Metrics_ParsesDeveloperList()
    {
        await using var app = await ScannedAppAsync();

        var all = await GetAsync(app, "/api/metrics");
        var one = await GetAsync(app, $"/api/metrics?developers={DevA}");
        var two = await GetAsync(app, $"/api/metrics?developers={DevA},{DevB}");

        Assert.Equal(2, all.GetProperty("series").GetArrayLength());
        Assert.Equal(DevA, Assert.Single(one.GetProperty("series").EnumerateArray()).GetProperty("developerKey").GetString());
        Assert.Equal(2, two.GetProperty("series").GetArrayLength());
    }

    [Fact]
    public async Task Metrics_FilterReviewedOnly()
    {
        await using var app = await ScannedAppAsync();
        Assert.Equal(1, BugsOf(await GetAsync(app, "/api/metrics?filter=AutomaticOnly"), DevA));

        var reviewedOnly = await GetAsync(app, "/api/metrics?filter=ReviewedOnly");

        Assert.Equal(0, BugsOf(reviewedOnly, DevA));
    }

    [Fact]
    public async Task Metrics_FollowUpDays_IsPassedThrough()
    {
        await using var app = await ScannedAppAsync();
        var share = Assert.Single((await app.Store.GetAttributionsAsync()).Single().Shares);
        Assert.Equal(10, share.LagDays);
        Assert.Equal(1, BugsOf(await GetAsync(app, "/api/metrics"), DevA));

        var withinZero = await GetAsync(app, "/api/metrics?followUpDays=0");
        var negative = await app.Client.GetAsync("/api/metrics?followUpDays=-1");

        Assert.Equal(0, BugsOf(withinZero, DevA));
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
    }

    [Theory]
    [InlineData("filter=Nope")]
    [InlineData("fromSprintId=abc")]
    [InlineData("toSprintId=1.5")]
    [InlineData("followUpDays=x")]
    [InlineData("includeInactive=maybe")]
    public async Task Metrics_BadValues_Return400WithError(string query)
    {
        await using var app = await TestApp.CreateAsync();

        var response = await app.Client.GetAsync("/api/metrics?" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Sprints_ReturnsCalendarInOrder()
    {
        await using var app = await ScannedAppAsync();

        var sprints = await GetAsync(app, "/api/sprints");

        var starts = sprints.EnumerateArray().Select(s => DateOnly.Parse(s.GetProperty("start").GetString()!)).ToList();
        Assert.NotEmpty(starts);
        Assert.Equal(starts.Order().ToList(), starts);
    }

    [Fact]
    public async Task Sprints_EmptyApp_ReturnsEmptyList()
    {
        await using var app = await TestApp.CreateAsync();

        Assert.Equal(0, (await GetAsync(app, "/api/sprints")).GetArrayLength());
    }
}
