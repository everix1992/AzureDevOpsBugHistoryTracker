using System.Globalization;
using System.Text.Json;
using BugTracker.Core.Model;

namespace BugTracker.Ado;

public static class DemoDataset
{
    public const string EstimateField = "Microsoft.VSTS.Scheduling.StoryPoints";

    private const int SprintCount = 8;
    private const int ArchivedSprints = 3;
    private const int FeatureCount = 3;
    private const int SupportFeatureId = 4;
    private const int StoryCount = 30;
    private const int BugCount = 40;
    private const int FirstStoryId = 100;
    private const int FirstBugId = 200;
    private const int SupportStoryIndex = 27;
    private const int TwoDeveloperStoryIndex = 5;

    private sealed record Person(string Key, string Name);

    private static readonly Person[] Developers =
    [
        new("dev-a@example.test", "Developer A"),
        new("dev-b@example.test", "Developer B"),
        new("dev-c@example.test", "Developer C"),
        new("dev-d@example.test", "Developer D"),
    ];

    private static readonly Person Qa = new("qa@example.test", "Tester QA");
    private static readonly Person Ba = new("ba@example.test", "Analyst BA");

    private sealed record Sprint(int Id, string Path, DateOnly Start, DateOnly Finish);

    private sealed record Step(string State, Person? Who, int DayOffset);

    public static FakeAdoClient Build(DateOnly today)
    {
        var fake = new FakeAdoClient();
        var sprints = BuildIterations(fake, today);
        var now = new DateTime(today.Year, today.Month, today.Day, 12, 0, 0, DateTimeKind.Utc);

        string[] featureTitles = ["Reporting dashboard", "Account settings", "Notification centre"];
        for (var f = 0; f < FeatureCount; f++)
            AddItem(fake, f + 1, "Feature", featureTitles[f], sprints[0], now, null, [], [new Step("Coding", Ba, 1)]);
        AddItem(fake, SupportFeatureId, "Feature", "Support", sprints[0], now, null, [], [new Step("Coding", Ba, 1)]);

        for (var s = 0; s < StoryCount; s++)
        {
            var feature = s == SupportStoryIndex ? SupportFeatureId : s % FeatureCount + 1;
            var sprint = sprints[s * SprintCount / StoryCount];
            var dev = Developers[s % Developers.Length];
            var steps = StorySteps(s, dev);
            AddItem(fake, FirstStoryId + s, "User Story", $"Demo story {s + 1}", sprint, now, null,
                [new AdoRelation(LinkTypes.Parent, feature)], steps, estimate: 1 + s % 5);
        }

        for (var b = 0; b < BugCount; b++)
        {
            var sprint = sprints[b * SprintCount / BugCount];
            var dev = Developers[(b + 1) % Developers.Length];
            AddItem(fake, FirstBugId + b, "Bug", $"Demo bug {b + 1}", sprint, now, "2 - High",
                BugRelations(b), BugSteps(b, dev));
        }

        string[] allStates = ["New", "Coding", "Awaiting Test", "Closed", "Removed"];
        foreach (var type in new[] { "Feature", "User Story", "Bug" }) fake.States[type] = [.. allStates];
        return fake;
    }

    private static List<AdoRelation> BugRelations(int b)
    {
        int Story(int index) => FirstStoryId + index % StoryCount;
        return b switch
        {
            0 => [Related(Story(0))],
            1 => [Related(Story(0)), Related(Story(1))],
            2 => [Related(Story(0)), Related(Story(3))],
            3 => [],
            4 => [Related(FirstBugId)],
            5 => [Related(Story(SupportStoryIndex))],
            6 => [Related(Story(TwoDeveloperStoryIndex))],
            _ => (b % 5) switch
            {
                0 => [Related(Story(b))],
                1 => [Related(Story(b)), Related(Story(b + 1))],
                2 => [],
                3 => [Related(Story(b + 7))],
                _ => [Related(FirstBugId + b - 1)],
            },
        };

        static AdoRelation Related(int target) => new(LinkTypes.Related, target);
    }

    private static List<Step> StorySteps(int s, Person dev)
    {
        var steps = new List<Step> { new("New", Ba, 0), new("Coding", dev, 2) };
        if (s == TwoDeveloperStoryIndex)
            steps.Add(new Step("Coding", Developers[(s + 1) % Developers.Length], 4));
        if (s == 28) return [.. steps, new Step("Removed", Ba, 6)];
        if (s == 29) return [new Step("New", Ba, 0)];
        if (s % 6 == 4) return steps;
        steps.Add(new Step("Awaiting Test", Qa, 8));
        if (s % 6 != 5) steps.Add(new Step("Closed", Qa, 10));
        return steps;
    }

    private static List<Step> BugSteps(int b, Person dev)
    {
        var steps = new List<Step> { new("New", Qa, 0), new("Coding", dev, 1) };
        switch (b % 8)
        {
            case 6: return steps;
            case 7: return [new Step("New", Qa, 0)];
            case 5: steps.Add(new Step("Removed", Qa, 3)); return steps;
        }
        steps.Add(new Step("Awaiting Test", Qa, 4));
        if (b % 8 != 4) steps.Add(new Step("Closed", Qa, 6));
        return steps;
    }

    private static void AddItem(FakeAdoClient fake, int id, string type, string title, Sprint sprint, DateTime now,
                                string? severity, List<AdoRelation> relations, List<Step> steps, double? estimate = null)
    {
        var sprintStart = new DateTime(sprint.Start.Year, sprint.Start.Month, sprint.Start.Day, 9, 0, 0, DateTimeKind.Utc);
        var revisions = new List<AdoRevision>();
        var rev = 0;
        foreach (var step in steps)
        {
            rev++;
            var when = sprintStart.AddDays(step.DayOffset + id % 3);
            if (when > now) when = now;
            var fields = new Dictionary<string, JsonElement>
            {
                ["System.State"] = Json(step.State),
                ["System.ChangedDate"] = Json(Iso(when)),
                ["System.IterationId"] = Json(sprint.Id),
                ["System.IterationPath"] = Json(sprint.Path),
            };
            if (step.Who is not null) fields["System.AssignedTo"] = PersonJson(step.Who);
            if (estimate is not null) fields[EstimateField] = Json(estimate.Value);
            revisions.Add(new AdoRevision(id, rev, fields));
        }

        var last = revisions[^1];
        var item = new Dictionary<string, JsonElement>(last.Fields)
        {
            ["System.TeamProject"] = Json("Demo"),
            ["System.WorkItemType"] = Json(type),
            ["System.Title"] = Json(title),
            ["System.CreatedDate"] = revisions[0].Fields["System.ChangedDate"],
            ["System.AreaPath"] = Json("Demo"),
        };
        if (severity is not null) item["Microsoft.VSTS.Common.Severity"] = Json(severity);
        fake.Items.Add(new AdoWorkItem(id, rev, item, relations));
        fake.Revisions[id] = revisions;
    }

    private static List<Sprint> BuildIterations(FakeAdoClient fake, DateOnly today)
    {
        const int rootId = 1, archiveId = 2, backlogId = 3, futureId = 4, firstSprintId = 10;
        fake.Iterations.Add(new IterationNode(rootId, "Demo", "Demo", null, null));
        fake.Iterations.Add(new IterationNode(archiveId, @"Demo\Archive", "Archive", null, null));
        fake.Iterations.Add(new IterationNode(backlogId, @"Demo\Backlog", "Backlog", null, null));
        fake.Iterations.Add(new IterationNode(futureId, @"Demo\Future", "Future", null, null));

        var sprints = new List<Sprint>();
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        for (var i = 0; i < SprintCount; i++)
        {
            var start = thisMonth.AddMonths(i - (SprintCount - 1));
            var finish = start.AddMonths(1).AddDays(-1);
            var name = start.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var path = i < ArchivedSprints ? $@"Demo\Archive\{name}" : $@"Demo\{name}";
            var sprint = new Sprint(firstSprintId + i, path, start, finish);
            sprints.Add(sprint);
            fake.Iterations.Add(new IterationNode(sprint.Id, path, name, start, finish));
        }
        return sprints;
    }

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value);

    private static JsonElement PersonJson(Person p) =>
        Json(new Dictionary<string, string> { ["id"] = p.Key, ["uniqueName"] = p.Key, ["displayName"] = p.Name });

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
