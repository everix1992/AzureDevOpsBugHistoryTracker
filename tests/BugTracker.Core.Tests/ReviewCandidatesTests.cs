using BugTracker.Core.Engine;
using static BugTracker.Core.Tests.SnapshotBuilder;

namespace BugTracker.Core.Tests;

public sealed class ReviewCandidatesTests
{
    private static SnapshotBuilder Base() => new SnapshotBuilder()
        .Sprint(1, "S1", "2026-02-01", "2026-02-28")
        .Sprint(2, "S2", "2026-03-01", "2026-03-15")
        .Developers("dev-a", "dev-b")
        .Feature(10);

    [Fact]
    public void For_OrdersRelatedStoriesThenBugsThenSiblings()
    {
        var (s, settings) = Base()
            .Story(100, parent: 10, devBy: ["dev-a"], devSprint: 1)
            .Story(101, parent: 10, devBy: ["dev-a"], devSprint: 2)
            .Story(102, parent: 10, devBy: ["dev-a"], devSprint: 1)
            .Bug(501)
            .Bug(500, parent: 10, created: "2026-03-20", related: [501, 100])
            .Build();

        var facts = ReviewCandidates.For(s.Items[500], s, settings);

        Assert.Equal([100, 501, 101, 102], facts.Select(f => f.ItemId));
        Assert.Equal([ReviewCandidates.RelatedStory, ReviewCandidates.RelatedBug, ReviewCandidates.SiblingStory,
            ReviewCandidates.SiblingStory], facts.Select(f => f.Source));
    }

    [Fact]
    public void For_ExcludesSiblingsFinishedAfterTheBug()
    {
        var (s, settings) = Base()
            .Story(101, parent: 10, devBy: ["dev-a"], devSprint: 2)
            .Story(102, parent: 10)
            .Bug(500, parent: 10, created: "2026-03-10")
            .Build();

        var facts = ReviewCandidates.For(s.Items[500], s, settings);

        Assert.Empty(facts);
    }

    [Fact]
    public void Describe_ReportsFacts()
    {
        var (s, settings) = Base()
            .Story(101, parent: 10, created: "2026-02-10", devBy: ["dev-b"], devSprint: 2)
            .Bug(500, parent: 10, created: "2026-03-24")
            .Build();

        var fact = ReviewCandidates.Describe(s.Items[500], s.Items[101], ReviewCandidates.SiblingStory, s, settings);

        Assert.True(fact.SameParentAsBug);
        Assert.True(fact.CreatedBeforeBug);
        Assert.Equal(9, fact.DaysFromDevFinishToBug);
        Assert.Equal(["dev-b"], fact.DeveloperKeys);
        Assert.Equal(2, fact.SprintIterationId);
        Assert.Equal(ReviewCandidates.SiblingStory, fact.Source);
    }

    [Fact]
    public void Describe_IgnoresDevelopmentAfterTheBugWasCreated()
    {
        var (s, settings) = Base()
            .Story(100, devBy: ["dev-a"], devSprint: 2)
            .Bug(500, created: "2026-03-05", related: [100])
            .Build();

        var fact = ReviewCandidates.Describe(s.Items[500], s.Items[100], ReviewCandidates.RelatedStory, s, settings);

        Assert.Equal(["dev-a"], fact.DeveloperKeys);
        Assert.False(fact.SameParentAsBug);
    }
}
