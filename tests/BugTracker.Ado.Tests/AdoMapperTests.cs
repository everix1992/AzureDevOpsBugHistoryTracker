using System.Text.Json;
using BugTracker.Core.Model;

namespace BugTracker.Ado.Tests;

public class AdoMapperTests
{
    private const string Estimate = "Microsoft.VSTS.Scheduling.StoryPoints";

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static async Task<IReadOnlyList<AdoWorkItem>> FixtureItems()
    {
        var handler = new StubHandler().Enqueue(StubHandler.Fixture("workitemsbatch.json"));
        var client = new AdoHttpClient(new HttpClient(handler), Rig.Project, "pat");
        return await client.GetWorkItemsAsync([100, 101], default);
    }

    private static AdoRevision RevisionWith(string? assignedTo)
    {
        var fields = new Dictionary<string, JsonElement>
        {
            ["System.State"] = J("\"Coding\""),
            ["System.ChangedDate"] = J("\"2026-03-03T10:00:00Z\""),
        };
        if (assignedTo is not null) fields["System.AssignedTo"] = J(assignedTo);
        return new AdoRevision(100, 2, fields);
    }

    [Fact]
    public async Task Mapper_ReadsFieldsAndParent()
    {
        var item = (await FixtureItems())[0];

        var wi = AdoMapper.ToWorkItem(item, Estimate);

        Assert.Equal(100, wi.Id);
        Assert.Equal("Bug", wi.Type);
        Assert.Equal("Totals are wrong on the summary page", wi.Title);
        Assert.Equal("Closed", wi.State);
        Assert.Equal(new DateTime(2026, 3, 2, 9, 0, 0, DateTimeKind.Utc), wi.CreatedUtc);
        Assert.Equal(new DateTime(2026, 3, 9, 14, 30, 0, DateTimeKind.Utc), wi.ChangedUtc);
        Assert.Equal(DateTimeKind.Utc, wi.ChangedUtc.Kind);
        Assert.Equal(4, wi.Rev);
        Assert.Equal(@"Demo\Web", wi.AreaPath);
        Assert.Equal(12, wi.IterationId);
        Assert.Equal(@"Demo\2026-03", wi.IterationPath);
        Assert.Equal(50, wi.ParentId);
        Assert.Equal(3, wi.Estimate);
        Assert.Equal("2 - High", wi.Severity);
        Assert.False(wi.IsGone);
        Assert.Equal("Demo", AdoMapper.ProjectOf(item));
    }

    [Fact]
    public async Task Mapper_ReadsLinksAndMissingOptionalFields()
    {
        var items = await FixtureItems();

        Assert.Equal(
            [new WorkItemLink(100, 101, LinkTypes.Related), new WorkItemLink(100, 50, LinkTypes.Parent)],
            AdoMapper.ToLinks(items[0]));
        var story = AdoMapper.ToWorkItem(items[1], Estimate);
        Assert.Null(story.ParentId);
        Assert.Null(story.Estimate);
        Assert.Null(story.Severity);
        Assert.Null(story.Reason);
    }

    [Fact]
    public void ProjectOf_IsNullWhenFieldAbsent()
    {
        var item = new AdoWorkItem(1, 1, new Dictionary<string, JsonElement>(), []);
        Assert.Null(AdoMapper.ProjectOf(item));
    }

    [Fact]
    public async Task Mapper_ReadsReasonAndRevisionEstimate()
    {
        var item = (await FixtureItems())[0];
        var fields = new Dictionary<string, JsonElement>
        {
            ["System.State"] = J("\"Coding\""),
            ["System.ChangedDate"] = J("\"2026-03-03T10:00:00Z\""),
            ["System.IterationId"] = J("12"),
            ["System.IterationPath"] = J("\"Demo\\\\2026-03\""),
            [Estimate] = J("5"),
            ["System.AssignedTo"] = J("{\"id\":\"dev-a@example.test\",\"displayName\":\"Developer A\"}"),
        };

        var revision = AdoMapper.ToRevision(new AdoRevision(100, 2, fields), Estimate);

        Assert.Equal("Duplicate", AdoMapper.ToWorkItem(item, Estimate).Reason);
        Assert.Equal(5, revision.Estimate);
        Assert.Equal(100, revision.WorkItemId);
        Assert.Equal(2, revision.Rev);
        Assert.Equal("Coding", revision.State);
        Assert.Equal(new DateTime(2026, 3, 3, 10, 0, 0, DateTimeKind.Utc), revision.ChangedUtc);
        Assert.Equal("dev-a@example.test", revision.AssignedToKey);
        Assert.Equal(12, revision.IterationId);
        Assert.Equal(@"Demo\2026-03", revision.IterationPath);
    }

    [Fact]
    public void Mapper_AssigneeObjectStringAndMissing()
    {
        var obj = AdoMapper.ToPerson(RevisionWith("{\"id\":\"dev-a@example.test\",\"uniqueName\":\"u\",\"displayName\":\"Developer A\"}"));
        Assert.Equal(("dev-a@example.test", "Developer A"), obj);

        var unique = AdoMapper.ToPerson(RevisionWith("{\"uniqueName\":\"dev-b@example.test\",\"displayName\":\"Developer B\"}"));
        Assert.Equal("dev-b@example.test", unique!.Value.Key);

        var nameOnly = AdoMapper.ToPerson(RevisionWith("{\"displayName\":\"Developer C\"}"));
        Assert.Equal(("Developer C", "Developer C"), nameOnly);

        var str = AdoMapper.ToPerson(RevisionWith("\"Developer D <dev-d@example.test>\""));
        Assert.Equal(("Developer D <dev-d@example.test>", "Developer D <dev-d@example.test>"), str);

        Assert.Null(AdoMapper.ToPerson(RevisionWith(null)));
        Assert.Null(AdoMapper.ToRevision(RevisionWith(null), Estimate).AssignedToKey);
    }

    [Theory]
    [InlineData(@"\Demo\Iteration\2026-03", @"Demo\2026-03")]
    [InlineData(@"\Demo\Iteration", "Demo")]
    public void NormalizeIterationPath_DropsIterationSegment(string input, string expected)
    {
        Assert.Equal(expected, AdoMapper.NormalizeIterationPath(input));
    }
}
