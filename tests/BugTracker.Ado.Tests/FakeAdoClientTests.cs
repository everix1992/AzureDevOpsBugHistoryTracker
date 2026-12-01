using System.Text.Json;
using BugTracker.Core.Model;

namespace BugTracker.Ado.Tests;

public class FakeAdoClientTests
{
    private static readonly DateOnly Today = new(2026, 9, 15);

    private static AdoWorkItem Item(int id, string type, string created, string changed) =>
        new(id, 1, new Dictionary<string, JsonElement>
        {
            ["System.WorkItemType"] = JsonSerializer.SerializeToElement(type),
            ["System.CreatedDate"] = JsonSerializer.SerializeToElement(created),
            ["System.ChangedDate"] = JsonSerializer.SerializeToElement(changed),
        }, []);

    [Fact]
    public async Task Fake_FiltersLikeTheRealQueries()
    {
        var fake = new FakeAdoClient();
        fake.Items.Add(Item(1, "Bug", "2026-01-10T00:00:00Z", "2026-03-05T00:00:00Z"));
        fake.Items.Add(Item(2, "Bug", "2026-02-01T00:00:00Z", "2026-02-10T00:00:00Z"));
        fake.Items.Add(Item(3, "User Story", "2026-02-20T00:00:00Z", "2026-03-01T00:00:00Z"));
        fake.Items.Add(Item(4, "Task", "2026-02-20T00:00:00Z", "2026-03-10T00:00:00Z"));

        var changed = await fake.FindChangedSinceAsync(["Bug", "User Story"], new DateOnly(2026, 3, 1), default);
        var created = await fake.FindCreatedBetweenAsync(["Bug", "User Story"], new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 20), default);

        Assert.Equal([1, 3], changed);
        Assert.Equal([2], created);
        Assert.Equal(["FindChangedSince", "FindCreatedBetween"], fake.Calls);
    }

    [Fact]
    public async Task Fake_ReturnsListsAndRecordsCalls()
    {
        var fake = new FakeAdoClient();
        fake.Items.Add(Item(1, "Bug", "2026-01-10T00:00:00Z", "2026-03-05T00:00:00Z"));
        fake.Revisions[1] = [new AdoRevision(1, 1, new Dictionary<string, JsonElement>())];
        fake.Iterations.Add(new IterationNode(1, "Demo", "Demo", null, null));
        fake.States["Bug"] = ["New", "Closed"];

        Assert.Single(await fake.GetWorkItemsAsync([1, 99], default));
        Assert.Single(await fake.GetRevisionsAsync(1, default));
        Assert.Empty(await fake.GetRevisionsAsync(2, default));
        Assert.Single(await fake.GetIterationsAsync(default));
        Assert.Equal(["New", "Closed"], await fake.GetStatesAsync("Bug", default));
        Assert.Empty(await fake.GetStatesAsync("Other", default));
        Assert.Contains("GetRevisions:1", fake.Calls);
    }

    [Fact]
    public async Task Fake_FailWithIsThrownByEveryCall()
    {
        var fake = new FakeAdoClient { FailWith = new AdoRequestException("down") };

        await Assert.ThrowsAsync<AdoRequestException>(() => fake.GetIterationsAsync(default));
        await Assert.ThrowsAsync<AdoRequestException>(() => fake.GetRevisionsAsync(1, default));
    }

    private static IEnumerable<string> Strings(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String: yield return e.GetString()!; break;
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    yield return p.Name;
                    foreach (var s in Strings(p.Value)) yield return s;
                }
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray())
                    foreach (var s in Strings(x)) yield return s;
                break;
        }
    }

    private static string Field(AdoWorkItem i, string name) => i.Fields[name].GetString()!;

    [Fact]
    public async Task Demo_ContainsEveryBugKind()
    {
        var demo = DemoDataset.Build(Today);
        var byId = demo.Items.ToDictionary(i => i.Id);
        var bugs = demo.Items.Where(i => Field(i, "System.WorkItemType") == "Bug").ToList();
        var stories = demo.Items.Where(i => Field(i, "System.WorkItemType") == "User Story").ToList();
        var features = demo.Items.Where(i => Field(i, "System.WorkItemType") == "Feature").ToList();

        Assert.Equal(4, features.Count);
        Assert.Contains(features, f => Field(f, "System.Title") == "Support");
        Assert.InRange(stories.Count, 25, 35);
        Assert.InRange(bugs.Count, 35, 45);
        Assert.All(demo.Items, i => Assert.Equal("Demo", Field(i, "System.TeamProject")));

        int? ParentOf(int id) => byId[id].Relations.SingleOrDefault(r => r.Rel == LinkTypes.Parent)?.TargetId;
        List<int> RelatedOf(AdoWorkItem b) => b.Relations.Where(r => r.Rel == LinkTypes.Related).Select(r => r.TargetId).ToList();
        string TypeOf(int id) => Field(byId[id], "System.WorkItemType");
        var supportId = features.Single(f => Field(f, "System.Title") == "Support").Id;

        var related = bugs.ToDictionary(b => b.Id, RelatedOf);
        var storyLinks = related.ToDictionary(kv => kv.Key, kv => kv.Value.Where(t => TypeOf(t) == "User Story").ToList());

        Assert.Contains(bugs, b => storyLinks[b.Id].Count == 1 && related[b.Id].Count == 1);
        Assert.Contains(bugs, b => storyLinks[b.Id].Count == 2 && storyLinks[b.Id].Select(s => ParentOf(s)).Distinct().Count() == 2);
        Assert.Contains(bugs, b => storyLinks[b.Id].Count == 2 && storyLinks[b.Id].Select(s => ParentOf(s)).Distinct().Count() == 1);
        Assert.Contains(bugs, b => related[b.Id].Count == 0);
        Assert.Contains(bugs, b => related[b.Id].Count > 0 && related[b.Id].All(t => TypeOf(t) == "Bug"));
        Assert.Contains(bugs, b => storyLinks[b.Id].Any(s => ParentOf(s) == supportId));

        var devs = new HashSet<string>(["dev-a@example.test", "dev-b@example.test", "dev-c@example.test", "dev-d@example.test"]);
        Assert.Contains(stories, s =>
            demo.Revisions[s.Id].Select(r => AdoMapper.ToPerson(r)?.Key).Where(k => k is not null && devs.Contains(k)).Distinct().Count() == 2);

        var states = demo.Items.Select(i => Field(i, "System.State")).Concat(demo.Revisions.Values.SelectMany(r => r).Select(r => r.Fields["System.State"].GetString()!)).ToHashSet();
        Assert.Superset(new HashSet<string>(["New", "Coding", "Awaiting Test", "Closed", "Removed"]), states);

        var everyString = demo.Items.SelectMany(i => i.Fields.Values.SelectMany(Strings))
            .Concat(demo.Revisions.Values.SelectMany(r => r).SelectMany(r => r.Fields.Values.SelectMany(Strings)))
            .Concat(demo.Iterations.Select(n => n.Path));
        Assert.All(everyString.Where(s => s.Contains('@')), s =>
            Assert.Matches(@"^[^@]*(@example\.test[^@]*)+$", s));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Demo_IterationsFollowTheSprintShape()
    {
        var demo = DemoDataset.Build(Today);

        var nodes = await demo.GetIterationsAsync(default);

        Assert.Equal("Demo", nodes[0].Path);
        var sprints = nodes.Where(n => n.Start is not null).ToList();
        Assert.Equal(8, sprints.Count);
        Assert.Equal(3, sprints.Count(n => n.Path.StartsWith(@"Demo\Archive\")));
        Assert.Contains(nodes, n => n.Path == @"Demo\Archive" && n.Start is null);
        Assert.Equal(2, nodes.Count(n => n.Start is null && n.Path != "Demo" && n.Path != @"Demo\Archive"));
        Assert.Equal(new DateOnly(2026, 9, 1), sprints.Max(n => n.Start));
        Assert.Equal(new DateOnly(2026, 2, 1), sprints.Min(n => n.Start));
        Assert.Equal(new DateOnly(2026, 9, 30), sprints.Max(n => n.Finish));
    }

    [Fact]
    public void Demo_IsDeterministic()
    {
        static string Dump(FakeAdoClient c) => JsonSerializer.Serialize(new
        {
            c.Items, c.Revisions, c.Iterations, c.States,
        });

        Assert.Equal(Dump(DemoDataset.Build(Today)), Dump(DemoDataset.Build(Today)));
    }
}
