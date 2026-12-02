using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BugTracker.Ado;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;
using static BugTracker.App.Tests.ScannerFixture;

namespace BugTracker.App.Tests;

public sealed class SettingsEndpointsTests
{
    private const string Pat = "secret-token";
    private const string OtherUrl = "https://dev.azure.com/other-org/Demo";
    private const string TeamUrl = "https://dev.azure.com/demo-org/Demo/Demo%20Team";

    private static readonly DateTimeOffset Dec1 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Dec1Date = new(2026, 12, 1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // failScans makes the scan a save requests fail at once, so it cannot change the state a test asserts on.
    private static async Task<TestApp> NewAppAsync(bool configured, bool failScans = false)
    {
        var app = await TestApp.CreateAsync(configured);
        app.Fixture.Time.SetUtcNow(Dec1);
        if (failScans) app.Fixture.Ado.FailWith = new AdoRequestException("scans are disabled in this test");
        return app;
    }

    private static async Task<HttpResponseMessage> PutAsync(TestApp app, TrackerSettings settings, string? pat = null,
        bool? resetData = null)
    {
        var response = await app.Client.PutAsJsonAsync("/api/settings", new { settings, pat, resetData }, Json);
        await DrainScansAsync(app);
        return response;
    }

    private static async Task DrainScansAsync(TestApp app)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (app.Coordinator.IsScanning)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The requested scan did not finish.");
            await Task.Delay(10);
        }
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static Task<HttpResponseMessage> StatesAsync(TestApp app) => app.Client.PostAsync("/api/ado/states", null);

    private static async Task<JsonElement> StatusAsync(TestApp app)
        => await app.Client.GetFromJsonAsync<JsonElement>("/api/status");

    private static DateOnly? Date(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : DateOnly.Parse(e.GetString()!);

    // Feature 10 holds story 100 (dev-a) and bug 500, attributed to it.
    private static async Task ScanAttributedBugAsync(TestApp app)
    {
        await app.Store.SetPersonFlagsAsync(DevA, isDeveloper: true, isActive: true, isMe: false);
        await app.Store.SaveScanStateAsync(await app.Store.GetScanStateAsync() with { Watermark = Dec1Date.AddDays(-7) });
        var f = app.Fixture;
        f.AddFeature(10);
        f.AddStory(100, parent: 10, created: f.DaysAgo(20), developer: DevA, finished: f.DaysAgo(15));
        f.AddBug(500, created: f.DaysAgo(3), parent: 10, related: [100]);
        var run = await app.Coordinator.RunExclusiveAsync(c => app.Scanner.RunRegularAsync(c), default);
        Assert.Equal(ScanResult.Succeeded, run.Result);
        Assert.Equal(AttributionStatus.Attributed, (await AttributionOfAsync(app, 500)).Status);
    }

    private static async Task<Attribution> AttributionOfAsync(TestApp app, int bugId)
        => (await app.Store.GetAttributionsAsync()).Single(a => a.BugId == bugId);

    private static WorkItem Item(int id, string type, string state, string? reason = null) => new()
    {
        Id = id, Type = type, Title = $"{type} {id}", State = state, Rev = 1, Reason = reason,
        CreatedUtc = DateTime.UtcNow, ChangedUtc = DateTime.UtcNow,
    };

    private static async Task<JsonElement> TestConnectionAsync(TestApp app)
    {
        var response = await app.Client.PostAsJsonAsync("/api/connection/test",
            new { projectUrl = "https://dev.azure.com/demo-org/Demo", pat = Pat }, Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    [Fact]
    public async Task Put_StoresPat_AndNeverReturnsIt()
    {
        await using var app = await NewAppAsync(configured: false);

        var response = await PutAsync(app, app.Fixture.Settings, Pat);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Pat, text);
        Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("hasPat").GetBoolean());
        var get = await app.Client.GetStringAsync("/api/settings");
        Assert.DoesNotContain(Pat, get);
        Assert.True(JsonDocument.Parse(get).RootElement.GetProperty("hasPat").GetBoolean());
        Assert.DoesNotContain(Pat, await app.Client.GetStringAsync("/api/status"));
        Assert.Equal(Pat, app.Credentials.ReadPat());
    }

    [Fact]
    public async Task Put_WithoutPat_KeepsStoredPat()
    {
        await using var app = await NewAppAsync(configured: false);
        await PutAsync(app, app.Fixture.Settings, Pat);

        var response = await PutAsync(app, app.Fixture.Settings with { ScanIntervalMinutes = 30 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Pat, app.Credentials.ReadPat());
        Assert.True((await BodyAsync(response)).GetProperty("hasPat").GetBoolean());
    }

    [Fact]
    public async Task Put_RejectsBadUrl()
    {
        await using var app = await NewAppAsync(configured: true);
        var before = await app.Store.GetSettingsAsync();

        foreach (var url in new[] { "not a url", "https://example.test/o/p" })
        {
            var response = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = url }, "other-token");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.False(string.IsNullOrEmpty((await BodyAsync(response)).GetProperty("error").GetString()));
        }

        Assert.Empty(app.Fixture.Ado.Calls);
        Assert.Equal(before.ProjectUrl, (await app.Store.GetSettingsAsync()).ProjectUrl);
        Assert.Equal("test-pat", app.Credentials.ReadPat());
    }

    [Fact]
    public async Task Test_ReportsBadUrl_WithoutCallingOut()
    {
        await using var app = await NewAppAsync(configured: true);

        var response = await app.Client.PostAsJsonAsync("/api/connection/test",
            new { projectUrl = "http://dev.azure.com/o/p", pat = Pat }, Json);

        var body = await BodyAsync(response);
        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Equal("BadUrl", body.GetProperty("kind").GetString());
        Assert.Empty(app.Fixture.Ado.Calls);
    }

    [Fact]
    public async Task Put_ChangedProjectUrl_NeedsReset()
    {
        await using var app = await NewAppAsync(configured: true);
        await ScanAttributedBugAsync(app);
        await app.Store.SaveReviewAsync(new ReviewDecision(500, ReviewOutcome.Defer, [], DateTime.UtcNow, "[]"));
        app.Fixture.Ado.FailWith = new AdoRequestException("scans are disabled in this test");

        var refused = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = OtherUrl });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.True((await BodyAsync(refused)).GetProperty("needsReset").GetBoolean());
        Assert.NotEmpty((await app.Store.LoadSnapshotAsync(app.Fixture.Settings)).Items);
        Assert.Equal(app.Fixture.Settings.ProjectUrl, (await app.Store.GetSettingsAsync()).ProjectUrl);

        var reset = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = OtherUrl }, resetData: true);

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Empty((await app.Store.LoadSnapshotAsync(app.Fixture.Settings)).Items);
        Assert.Empty(await app.Store.GetReviewsAsync());
        Assert.Equal(OtherUrl, (await app.Store.GetSettingsAsync()).ProjectUrl);
    }

    [Fact]
    public async Task Put_TeamUrl_IsRefused()
    {
        await using var app = await NewAppAsync(configured: true, failScans: true);

        var response = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = TeamUrl });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("https://dev.azure.com/{organisation}/{project}", (await BodyAsync(response)).GetProperty("error").GetString());
        Assert.Equal(app.Fixture.Settings.ProjectUrl, (await app.Store.GetSettingsAsync()).ProjectUrl);
    }

    [Theory]
    [InlineData("https://dev.azure.com/demo-org/Demo/", "https://dev.azure.com/demo-org/Demo")]
    [InlineData("https://dev.azure.com/Demo-Org/demo", "https://dev.azure.com/Demo-Org/demo")]
    [InlineData("https://dev.azure.com/demo-org/Demo/_workitems/edit/500", "https://dev.azure.com/demo-org/Demo")]
    public async Task Put_SameProjectWrittenDifferently_KeepsDataWithoutReset(string url, string stored)
    {
        await using var app = await NewAppAsync(configured: true);
        await ScanAttributedBugAsync(app);
        await app.Store.SaveReviewAsync(new ReviewDecision(500, ReviewOutcome.Defer, [], DateTime.UtcNow, "[]"));
        app.Fixture.Ado.FailWith = new AdoRequestException("scans are disabled in this test");

        var response = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = url });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(stored, (await app.Store.GetSettingsAsync()).ProjectUrl);
        Assert.NotEmpty((await app.Store.LoadSnapshotAsync(app.Fixture.Settings)).Items);
        Assert.Single(await app.Store.GetReviewLogAsync());
    }

    [Theory]
    [InlineData("https://dev.azure.com/demo-org/Demo")]
    [InlineData("https://dev.azure.com/demo-org/Demo/")]
    public async Task Put_ResetWithUnchangedProject_Is400_AndDeletesNothing(string url)
    {
        await using var app = await NewAppAsync(configured: true);
        await ScanAttributedBugAsync(app);
        await app.Store.SaveReviewAsync(new ReviewDecision(500, ReviewOutcome.Defer, [], DateTime.UtcNow, "[]"));
        app.Fixture.Ado.FailWith = new AdoRequestException("scans are disabled in this test");

        var response = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = url }, resetData: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrEmpty((await BodyAsync(response)).GetProperty("error").GetString()));
        Assert.NotEmpty((await app.Store.LoadSnapshotAsync(app.Fixture.Settings)).Items);
        Assert.Single(await app.Store.GetReviewLogAsync());
    }

    [Fact]
    public async Task Put_ResetWithNoStoredData_Is400()
    {
        await using var app = await NewAppAsync(configured: false, failScans: true);

        var response = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = OtherUrl }, Pat, resetData: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(app.Credentials.ReadPat());
    }

    [Fact]
    public async Task Reset_InitialisesLikeFirstSetup()
    {
        await using var app = await NewAppAsync(configured: true, failScans: true);
        await app.Store.SaveScanStateAsync(new ScanState(new DateOnly(2026, 11, 1), null, null, false, null));
        // A reset is only accepted over stored data.
        await app.Store.UpsertWorkItemsAsync([Item(1, BugType, New)], []);

        var response = await PutAsync(app, app.Fixture.Settings with { ProjectUrl = OtherUrl }, resetData: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await app.Store.GetScanStateAsync();
        Assert.Equal(Dec1Date, state.Watermark);
        Assert.Equal(new DateOnly(2026, 1, 1), state.BackfillNextMonth);
        Assert.Equal(Dec1Date, state.BackfillUntil);
    }

    [Fact]
    public async Task Put_RequestsAScan()
    {
        await using var app = await NewAppAsync(configured: true);

        var response = await app.Client.PutAsJsonAsync("/api/settings",
            new { settings = app.Fixture.Settings with { ScanIntervalMinutes = 30 } }, Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var runs = await app.WaitForRunsAsync(1);
        Assert.Equal(ScanKind.Regular, runs[0].Kind);
        await DrainScansAsync(app);
    }

    [Fact]
    public async Task Put_TypeChange_SuggestsBackfill()
    {
        await using var app = await NewAppAsync(configured: true);
        await ScanAttributedBugAsync(app);
        var withDefect = app.Fixture.Settings with { BugTypes = [BugType, "Defect"] };

        Assert.True((await BodyAsync(await PutAsync(app, withDefect))).GetProperty("backfillSuggested").GetBoolean());
        Assert.False((await BodyAsync(await PutAsync(app, withDefect with { ScanIntervalMinutes = 30 })))
            .GetProperty("backfillSuggested").GetBoolean());
    }

    [Fact]
    public async Task BackfillStart_SchedulesFromStartDateToToday()
    {
        await using var app = await NewAppAsync(configured: true);
        await app.Store.SaveSettingsAsync(app.Fixture.Settings with { TrackingStartDate = new DateOnly(2026, 3, 10) });

        var response = await app.Client.PostAsync("/api/backfill/start", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.True(body.GetProperty("pending").GetBoolean());
        Assert.Equal(new DateOnly(2026, 3, 1), Date(body.GetProperty("nextMonth")));
        Assert.Equal(Dec1Date, Date(body.GetProperty("until")));
        Assert.Equal(new DateOnly(2026, 3, 1), (await app.Store.GetScanStateAsync()).BackfillNextMonth);
    }

    [Fact]
    public async Task BackfillStart_Returns409_WhenNotConfigured()
    {
        await using var app = await NewAppAsync(configured: false);

        var response = await app.Client.PostAsync("/api/backfill/start", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null((await app.Store.GetScanStateAsync()).BackfillNextMonth);
    }

    [Fact]
    public async Task Put_EarlierStartDate_DuringPendingBackfill_KeepsPendingMonths()
    {
        await using var app = await NewAppAsync(configured: true, failScans: true);
        await app.Store.SaveSettingsAsync(app.Fixture.Settings with { TrackingStartDate = new DateOnly(2026, 6, 1) });
        await app.ScheduleBackfillAsync(new DateOnly(2026, 6, 1), Dec1Date);
        await app.Store.SaveScanStateAsync(await app.Store.GetScanStateAsync()
            with { BackfillNextMonth = new DateOnly(2026, 7, 1) });

        var response = await PutAsync(app, app.Fixture.Settings with { TrackingStartDate = new DateOnly(2026, 1, 1) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await app.Store.GetScanStateAsync();
        Assert.Equal(new DateOnly(2026, 1, 1), state.BackfillNextMonth);
        Assert.Equal(Dec1Date, state.BackfillUntil);
    }

    [Fact]
    public async Task States_IncludeHistoricalOnes()
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.States[BugType] = [New, Coding, Closed];
        app.Fixture.Ado.States[StoryType] = [New, Coding, Closed];
        await app.Store.UpsertWorkItemsAsync([Item(10, StoryType, Closed)], []);
        await app.Store.ReplaceRevisionsAsync(10,
        [
            new Revision(10, 1, DateTime.UtcNow, "Retired Coding", null, null, "", null),
            new Revision(10, 2, DateTime.UtcNow, Closed, null, null, "", null),
        ]);

        var types = await BodyAsync(await StatesAsync(app));

        var story = types.EnumerateArray().Single(t => t.GetProperty("type").GetString() == StoryType)
            .GetProperty("states").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!,
                s => s.GetProperty("historicalOnly").GetBoolean());
        Assert.True(story["Retired Coding"]);
        Assert.False(story[Closed]);
        Assert.False(story[New]);
    }

    [Fact]
    public async Task Reasons_ListsDistinctValues()
    {
        await using var app = await NewAppAsync(configured: true);
        await app.Store.UpsertWorkItemsAsync(
        [
            Item(1, BugType, New, "Fixed"), Item(2, BugType, New, "Duplicate"), Item(3, BugType, New, "Fixed"),
            Item(4, BugType, New), Item(5, StoryType, New, "Story Reason"),
        ], []);

        var reasons = await app.Client.GetFromJsonAsync<string[]>("/api/settings/reasons");
        Assert.NotNull(reasons);

        Assert.Equal(["Duplicate", "Fixed"], reasons);
    }

    [Fact]
    public async Task Put_RejectsTinyInterval()
    {
        await using var app = await NewAppAsync(configured: true);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await PutAsync(app, app.Fixture.Settings with { ScanIntervalMinutes = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PutAsync(app, app.Fixture.Settings with { ScanIntervalMinutes = 1441 })).StatusCode);
    }

    [Fact]
    public async Task Put_RejectsRequestRateOutOfRange()
    {
        await using var app = await NewAppAsync(configured: true);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await PutAsync(app, app.Fixture.Settings with { MaxRequestsPerMinute = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PutAsync(app, app.Fixture.Settings with { MaxRequestsPerMinute = 601 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PutAsync(app, app.Fixture.Settings with { MaxRequestsPerMinute = 60 })).StatusCode);
    }

    [Fact]
    public async Task Put_RejectsPortOutOfRange()
    {
        await using var app = await NewAppAsync(configured: true);

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(app, app.Fixture.Settings with { Port = 80 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PutAsync(app, app.Fixture.Settings with { Port = 65536 })).StatusCode);
    }

    [Fact]
    public async Task Put_ReRunsAttribution()
    {
        await using var app = await NewAppAsync(configured: true);
        await ScanAttributedBugAsync(app);
        app.Fixture.Ado.FailWith = new AdoRequestException("scans are disabled in this test");

        var response = await PutAsync(app, app.Fixture.Settings with { ExcludedAncestorIds = [10] });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var attribution = await AttributionOfAsync(app, 500);
        Assert.Equal((AttributionStatus.OutOfScope, OutOfScopeReason.ExcludedAncestor),
            (attribution.Status, attribution.OutOfScopeReason));
    }

    [Fact]
    public async Task Put_EarlierStartDate_SchedulesBackfill()
    {
        await using var app = await NewAppAsync(configured: true, failScans: true);
        await app.Store.SaveSettingsAsync(app.Fixture.Settings with { TrackingStartDate = new DateOnly(2026, 6, 1) });

        var response = await PutAsync(app, app.Fixture.Settings with { TrackingStartDate = new DateOnly(2026, 1, 1) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var backfill = (await StatusAsync(app)).GetProperty("backfill");
        Assert.True(backfill.GetProperty("pending").GetBoolean());
        Assert.Equal(new DateOnly(2026, 1, 1), Date(backfill.GetProperty("nextMonth")));
        Assert.Equal(new DateOnly(2026, 6, 1), Date(backfill.GetProperty("until")));
    }

    [Fact]
    public async Task FirstPut_WithPastDate_SchedulesBackfillToToday()
    {
        await using var app = await NewAppAsync(configured: false, failScans: true);

        var response = await PutAsync(app, app.Fixture.Settings with { TrackingStartDate = new DateOnly(2026, 1, 1) }, Pat);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await app.Store.GetScanStateAsync();
        Assert.Equal(new DateOnly(2026, 1, 1), state.BackfillNextMonth);
        Assert.Equal(Dec1Date, state.BackfillUntil);
    }

    [Fact]
    public async Task FirstPut_SetsWatermarkToToday()
    {
        await using var app = await NewAppAsync(configured: false, failScans: true);

        await PutAsync(app, app.Fixture.Settings, Pat);
        Assert.Equal(Dec1Date, (await app.Store.GetScanStateAsync()).Watermark);

        app.Fixture.Time.SetUtcNow(Dec1.AddDays(5));
        await PutAsync(app, app.Fixture.Settings with { ScanIntervalMinutes = 30 });
        Assert.Equal(Dec1Date, (await app.Store.GetScanStateAsync()).Watermark);
    }

    [Fact]
    public async Task Test_ReportsOk()
    {
        await using var app = await NewAppAsync(configured: true);

        var body = await TestConnectionAsync(app);

        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.Equal("Ok", body.GetProperty("kind").GetString());
        Assert.Contains("GetIterations", app.Fixture.Ado.Calls);
    }

    [Fact]
    public async Task Test_ReportsAuth()
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.FailWith = new AdoAuthenticationException($"rejected {Pat}");

        var body = await TestConnectionAsync(app);

        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Equal("Auth", body.GetProperty("kind").GetString());
        Assert.DoesNotContain(Pat, body.GetRawText());
    }

    [Fact]
    public async Task Test_ReportsOther_WithoutPat()
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.FailWith = new AdoRequestException($"HTTP 500 while using {Pat}");

        var body = await TestConnectionAsync(app);

        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Equal("Other", body.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetString()));
        Assert.DoesNotContain(Pat, body.GetRawText());
    }

    [Fact]
    public async Task States_AreListedBeforeAnyAreMapped()
    {
        await using var app = await NewAppAsync(configured: false);
        await app.Store.SaveSettingsAsync(app.Fixture.Settings with { States = new() });
        app.Credentials.WritePat(Pat);
        app.Fixture.Ado.States[BugType] = [New, Closed];
        app.Fixture.Ado.States[StoryType] = [New];

        var response = await StatesAsync(app);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await BodyAsync(response)).GetArrayLength());
    }

    [Fact]
    public async Task States_Returns409_WithoutUrlOrPat()
    {
        await using var app = await NewAppAsync(configured: false);

        Assert.Equal(HttpStatusCode.Conflict, (await StatesAsync(app)).StatusCode);
    }

    [Fact]
    public async Task States_ReadsEachConfiguredType()
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.States[BugType] = [New, Closed];
        app.Fixture.Ado.States[StoryType] = [New, Coding];

        var types = (await BodyAsync(await StatesAsync(app))).EnumerateArray().ToList();

        Assert.Equal([BugType, StoryType], types.Select(t => t.GetProperty("type").GetString()));
        Assert.Equal([New, Closed],
            types[0].GetProperty("states").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        Assert.Equal([New, Coding],
            types[1].GetProperty("states").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task States_OldGetRoute_DoesNotCallAzureDevOps()
    {
        await using var app = await NewAppAsync(configured: true);
        using var noHeader = app.Create(withHeader: false);

        var response = await noHeader.GetAsync("/api/ado/states");

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.DoesNotContain(app.Fixture.Ado.Calls, c => c.StartsWith("GetStates", StringComparison.Ordinal));
    }

    [Fact]
    public async Task States_WaitsForTheScanGate()
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.States[BugType] = [New];
        var release = new TaskCompletionSource();
        var holder = app.Coordinator.RunExclusiveAsync(async _ =>
        {
            await release.Task;
            return true;
        }, default);

        var request = StatesAsync(app);
        await Task.Delay(200);
        Assert.False(request.IsCompleted);
        Assert.DoesNotContain(app.Fixture.Ado.Calls, c => c.StartsWith("GetStates", StringComparison.Ordinal));

        release.SetResult();
        await holder;
        Assert.Equal(HttpStatusCode.OK, (await request.WaitAsync(TimeSpan.FromSeconds(30))).StatusCode);
    }

    public static TheoryData<Exception> TransportFailures => new()
    {
        new HttpRequestException($"connection refused while using {Pat}"),
        new TaskCanceledException($"timed out while using {Pat}"),
    };

    [Theory]
    [MemberData(nameof(TransportFailures))]
    public async Task States_TransportFailure_Is502WithFixedMessage(Exception failure)
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.FailWith = failure;

        var response = await StatesAsync(app);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal("Azure DevOps could not be reached.", JsonDocument.Parse(text).RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain(Pat, text);
    }

    [Fact]
    public async Task States_RequestFailure_Is502()
    {
        await using var app = await NewAppAsync(configured: true);
        app.Fixture.Ado.FailWith = new AdoRequestException("HTTP 500");

        Assert.Equal(HttpStatusCode.BadGateway, (await StatesAsync(app)).StatusCode);
    }
}
