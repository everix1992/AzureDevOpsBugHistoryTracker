using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BugTracker.Core.Model;
using static BugTracker.App.Tests.ScannerFixture;

namespace BugTracker.App.Tests;

public sealed class PeopleEndpointsTests
{
    private const string BaKey = "ba-a@example.test";

    private static WorkItem Story(int id, string state) => new()
    {
        Id = id, Type = StoryType, Title = $"Story {id}", State = state, Rev = 1,
        CreatedUtc = DateTime.UtcNow, ChangedUtc = DateTime.UtcNow,
    };

    private static async Task DrainScansAsync(TestApp app)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (app.Coordinator.IsScanning)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("A scan did not finish.");
            await Task.Delay(10);
        }
    }

    // Bug 500 relates to story 100 (dev-a), who is not ticked as a developer yet, so the bug needs review.
    private static void AddBugWithUntickedDeveloper(TestApp app)
    {
        var f = app.Fixture;
        f.AddFeature(10);
        f.AddStory(100, parent: 10, created: f.TodayAt(8), developer: DevA);
        f.AddBug(500, created: f.TodayAt(10), parent: 10, related: [100]);
    }

    private static async Task<Attribution> AttributionOfAsync(TestApp app, int bugId)
        => (await app.Store.GetAttributionsAsync()).Single(a => a.BugId == bugId);

    // The recompute after a person change runs in the background, so the test waits for its result.
    private static async Task<Attribution> AttributionOnceAsync(TestApp app, int bugId, AttributionStatus status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var attribution = await AttributionOfAsync(app, bugId);
            if (attribution.Status == status) return attribution;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Bug {bugId} never became {status}.");
            await Task.Delay(10);
        }
    }

    private static Task<ScanRun> ScanAsync(TestApp app)
        => app.Coordinator.RunExclusiveAsync(c => app.Scanner.RunRegularAsync(c), default);

    [Fact]
    public async Task People_FlagsSeenInDevelopment()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        await app.Store.UpsertPeopleAsync([(BaKey, "Analyst A")]);
        await app.Store.UpsertWorkItemsAsync([Story(100, Coding), Story(101, New)], []);
        await app.Store.ReplaceRevisionsAsync(100,
        [
            new Revision(100, 1, DateTime.UtcNow, New, null, null, "", null),
            new Revision(100, 2, DateTime.UtcNow, Coding, DevA, null, "", null),
        ]);
        await app.Store.ReplaceRevisionsAsync(101, [new Revision(101, 1, DateTime.UtcNow, New, BaKey, null, "", null)]);

        var people = (await app.Client.GetFromJsonAsync<JsonElement>("/api/people")).EnumerateArray().ToList();

        Assert.Equal(new[] { DevA, DevB, BaKey }.Order(), people.Select(p => p.GetProperty("key").GetString()!).Order());
        Assert.Equal(DevA, people[0].GetProperty("key").GetString());
        Assert.True(people[0].GetProperty("seenInDevelopment").GetBoolean());
        Assert.False(people.Single(p => p.GetProperty("key").GetString() == BaKey).GetProperty("seenInDevelopment")
            .GetBoolean());
        Assert.Equal("Developer A", people[0].GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task People_CountsOnHoldDuringDevelopmentAsSeenInDevelopment()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        await app.Store.UpsertPeopleAsync([(BaKey, "Analyst A")]);
        await app.Store.UpsertWorkItemsAsync([Story(100, Paused), Story(101, Paused)], []);
        await app.Store.ReplaceRevisionsAsync(100,
        [
            new Revision(100, 1, DateTime.UtcNow, Coding, null, null, "", null),
            new Revision(100, 2, DateTime.UtcNow, Paused, BaKey, null, "", null),
        ]);
        await app.Store.ReplaceRevisionsAsync(101,
        [
            new Revision(101, 1, DateTime.UtcNow, New, null, null, "", null),
            new Revision(101, 2, DateTime.UtcNow, Paused, DevB, null, "", null),
        ]);

        var people = (await app.Client.GetFromJsonAsync<JsonElement>("/api/people")).EnumerateArray()
            .ToDictionary(p => p.GetProperty("key").GetString()!, p => p.GetProperty("seenInDevelopment").GetBoolean());

        Assert.True(people[BaKey]);
        Assert.False(people[DevB]);
    }

    [Fact]
    public async Task PutPerson_UpdatesFlags_AndReRuns()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        AddBugWithUntickedDeveloper(app);
        await ScanAsync(app);
        Assert.Equal(ReviewReason.NoDeveloperFound, (await AttributionOfAsync(app, 500)).ReviewReason);

        var response = await app.Client.PutAsJsonAsync($"/api/people/{DevA}",
            new { isDeveloper = true, isActive = true, isMe = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AttributionOnceAsync(app, 500, AttributionStatus.Attributed);
        var person = (await app.Store.GetPeopleAsync()).Single(p => p.Key == DevA);
        Assert.True(person is { IsDeveloper: true, IsActive: true, IsMe: true });
    }

    [Fact]
    public async Task PutPerson_UnknownKey_404()
    {
        await using var app = await TestApp.CreateAsync(configured: true);

        var response = await app.Client.PutAsJsonAsync("/api/people/nobody@example.test",
            new { isDeveloper = true, isActive = true, isMe = false });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PutPerson_DuringScan_SavesAtOnceAndIsApplied()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        AddBugWithUntickedDeveloper(app);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Factory.BeforeRegularQuery = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        Assert.Equal(HttpStatusCode.Accepted, (await app.Client.PostAsync("/api/scan", null)).StatusCode);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var put = await app.Client.PutAsJsonAsync($"/api/people/{DevA}", new { isDeveloper = true, isActive = true, isMe = false })
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.True((await put.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isDeveloper").GetBoolean());

        release.SetResult();
        await DrainScansAsync(app);
        var attribution = await AttributionOnceAsync(app, 500, AttributionStatus.Attributed);
        Assert.Equal(DevA, Assert.Single(attribution.Shares).DeveloperKey);
    }
}
