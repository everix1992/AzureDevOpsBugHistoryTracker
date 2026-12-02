using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BugTracker.Core.Model;
using static BugTracker.App.Tests.ScannerFixture;

namespace BugTracker.App.Tests;

public sealed class StatusEndpointsTests
{
    private static async Task<JsonElement> GetStatusAsync(TestApp app)
    {
        var response = await app.Client.GetAsync("/api/status");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Unmapped(JsonElement status)
        => status.GetProperty("unmappedStates").EnumerateArray()
            .Select(s => $"{s.GetProperty("type").GetString()}/{s.GetProperty("state").GetString()}").ToArray();

    private static WorkItem Item(int id, string type, string state) => new()
    {
        Id = id, Type = type, Title = $"{type} {id}", State = state, Rev = 1,
        CreatedUtc = DateTime.UtcNow, ChangedUtc = DateTime.UtcNow,
    };

    [Fact]
    public async Task Status_NotConfiguredOnFreshStore()
    {
        await using var app = await TestApp.CreateAsync();
        var status = await GetStatusAsync(app);
        Assert.False(status.GetProperty("configured").GetBoolean());
        Assert.False(status.GetProperty("hasPat").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("lastScan").ValueKind);
        Assert.False(status.GetProperty("demo").GetBoolean());
    }

    [Fact]
    public async Task Status_ListsUnmappedStates()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        await app.Store.UpsertWorkItemsAsync([Item(1, BugType, "Brand New State"), Item(2, BugType, New)], []);

        var status = await GetStatusAsync(app);

        Assert.True(status.GetProperty("configured").GetBoolean());
        Assert.Equal([$"{BugType}/Brand New State"], Unmapped(status));
    }

    [Fact]
    public async Task Status_ListsUnmappedHistoricalStates()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        await app.Store.UpsertWorkItemsAsync([Item(10, StoryType, Closed)], []);
        await app.Store.ReplaceRevisionsAsync(10,
        [
            new Revision(10, 1, DateTime.UtcNow, "Retired Coding", null, null, "", null),
            new Revision(10, 2, DateTime.UtcNow, Closed, null, null, "", null),
        ]);

        Assert.Equal([$"{StoryType}/Retired Coding"], Unmapped(await GetStatusAsync(app)));
    }

    [Fact]
    public async Task Scan_Returns202_ThenStatusShowsLastScan()
    {
        await using var app = await TestApp.CreateAsync(configured: true);

        var response = await app.Client.PostAsync("/api/scan", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await app.FirstFinishedScan.WaitAsync(TimeSpan.FromSeconds(30));

        var status = await GetStatusAsync(app);
        Assert.Equal("Succeeded", status.GetProperty("lastScan").GetProperty("result").GetString());
        Assert.Single(await app.Client.GetFromJsonAsync<JsonElement[]>("/api/scans") ?? []);
    }

    [Fact]
    public async Task Scan_Returns409_WhenNotConfigured()
    {
        await using var app = await TestApp.CreateAsync();
        var response = await app.Client.PostAsync("/api/scan", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(string.IsNullOrEmpty((await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("error").GetString()));
        Assert.Empty(await app.Store.GetRecentScanRunsAsync(10));
    }

    [Fact]
    public async Task Scan_Returns409_WhenBusy()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Factory.BeforeRegularQuery = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };

        Assert.Equal(HttpStatusCode.Accepted, (await app.Client.PostAsync("/api/scan", null)).StatusCode);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True((await GetStatusAsync(app)).GetProperty("scanning").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await app.Client.PostAsync("/api/scan", null)).StatusCode);

        release.SetResult();
        await app.FirstFinishedScan.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Single(await app.Store.GetRecentScanRunsAsync(10));
    }
}
