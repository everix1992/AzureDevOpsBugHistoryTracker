using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using static BugTracker.Core.Tests.SnapshotBuilder;

namespace BugTracker.Core.Tests;

public class AttributionEngineTests
{
    private static SnapshotBuilder Builder() => new SnapshotBuilder()
        .Sprint(1, "2026-01", "2026-01-01", "2026-01-31")
        .Sprint(2, "2026-02", "2026-02-01", "2026-02-28")
        .Sprint(3, "2026-03", "2026-03-01", "2026-03-31")
        .Feature(10);

    private static Attribution Run(SnapshotBuilder builder, int bugId = 500)
    {
        var (s, settings) = builder.Build();
        return Assert.Single(AttributionEngine.Run(s, settings), a => a.BugId == bugId);
    }

    private static ReviewDecision Decision(ReviewOutcome outcome, params ReviewChoice[] choices)
        => new(500, outcome, choices, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), "[]");

    private static void AssertOutdated(Attribution a)
    {
        Assert.Equal(AttributionStatus.NeedsReview, a.Status);
        Assert.Equal(ReviewReason.ReviewOutdated, a.ReviewReason);
        Assert.Empty(a.Shares);
    }

    [Fact]
    public void SingleRelatedStory_IsAttributedToItsDeveloper_InDevelopmentSprint()
    {
        var (s, settings) = new SnapshotBuilder()
            .Sprint(1, "2026-01", "2026-01-01", "2026-01-31").Sprint(2, "2026-02", "2026-02-01", "2026-02-28")
            .Developers("dev-a").Feature(10)
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100])
            .Build();

        var a = Assert.Single(AttributionEngine.Run(s, settings));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equal(AttributionMethod.Rule, a.Method);
        Assert.Equal("single-related-story", a.Rule);
        Assert.Equal(2, a.FoundSprintIterationId);
        var share = Assert.Single(a.Shares);
        Assert.Equal(new AttributionShare(500, 100, "dev-a", 1, 1.0, LagDays: 10), share);  // 31 Jan to 10 Feb
    }

    [Fact]
    public void StoryOnHoldBeforeTest_CountsTheHolderAndTheSprintItLeftDevelopment()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Story(100, parent: 10, created: "2026-01-05")
            .Revision(100, Coding, "dev-a", "2026-01-10", sprint: 1)
            .Revision(100, Paused, "dev-b", "2026-01-25", sprint: 1)
            .Revision(100, Paused, "dev-b", "2026-02-03", sprint: 2)
            .Revision(100, AwaitingTest, "dev-b", "2026-02-12", sprint: 2)
            .Revision(100, AwaitingTest, "qa-a", "2026-03-02", sprint: 3)
            .Bug(500, parent: 10, created: "2026-03-05", related: [100]));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equivalent(new[]
        {
            new AttributionShare(500, 100, "dev-a", 2, 0.5, LagDays: 21),
            new AttributionShare(500, 100, "dev-b", 2, 0.5, LagDays: 21),
        }, a.Shares);
    }

    [Fact]
    public void StoryWithTwoDevelopers_SplitsHalfEach()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a", "dev-b"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100]));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equivalent(new[]
        {
            new AttributionShare(500, 100, "dev-a", 1, 0.5, 10),
            new AttributionShare(500, 100, "dev-b", 1, 0.5, 10),
        }, a.Shares, strict: true);
    }

    [Fact]
    public void ReviewDecision_BeatsTheRule()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Story(101, parent: 10, created: "2026-01-05", devBy: ["dev-b"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100])
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(101, null))));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equal(AttributionMethod.Review, a.Method);
        Assert.Null(a.Rule);
        Assert.Equal(new AttributionShare(500, 101, "dev-b", 1, 1.0, 10), Assert.Single(a.Shares));
    }

    [Fact]
    public void ReviewToTwoItems_SplitsEvenly()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Story(101, parent: 10, created: "2026-01-05", devBy: ["dev-a", "dev-b"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10")
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(100, null), new ReviewChoice(101, null))));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equivalent(new[]
        {
            new AttributionShare(500, 100, "dev-a", 1, 0.5, 10),
            new AttributionShare(500, 101, "dev-a", 1, 0.25, 10),
            new AttributionShare(500, 101, "dev-b", 1, 0.25, 10),
        }, a.Shares, strict: true);
        Assert.Equal(1.0, a.Shares.Sum(x => x.Weight), precision: 10);
    }

    [Fact]
    public void ReviewWithDeveloperOverride_UsesIt()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Story(102, parent: 10, created: "2026-01-05")
            .Bug(500, parent: 10, created: "2026-02-10")
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(102, "dev-b"))));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equal(new AttributionShare(500, 102, "dev-b", null, 1.0, null), Assert.Single(a.Shares));
    }

    [Fact]
    public void ReviewToRelatedBug_UsesThatBugsFixer()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Bug(501, parent: 10, created: "2026-01-03", devBy: ["dev-b"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [501])
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(501, null))));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equal(AttributionMethod.Review, a.Method);
        Assert.Equal(new AttributionShare(500, 501, "dev-b", 1, 1.0, 10), Assert.Single(a.Shares));
    }

    [Fact]
    public void DeveloperWhoJoinedAfterTheBug_GetsNoShare()
    {
        var a = Run(Builder().Developers("dev-a", "dev-b")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100])
            .Revision(100, Coding, "dev-b", "2026-03-05", sprint: 3));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        var share = Assert.Single(a.Shares);
        Assert.Equal("dev-a", share.DeveloperKey);
        Assert.Equal(1.0, share.Weight);
    }

    [Fact]
    public void LagDays_IsZeroWhenBugRaisedBeforeDevFinished()
    {
        var a = Run(Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-01", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-01-15", related: [100]));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equal(0, Assert.Single(a.Shares).LagDays);
    }

    [Fact]
    public void LagDays_IsNullWhenCauseNeverFinishedDevelopment()
    {
        var a = Run(Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-05")
            .Revision(100, Coding, "dev-a", "2026-01-10", sprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100]));

        Assert.Equal(AttributionStatus.Attributed, a.Status);
        var share = Assert.Single(a.Shares);
        Assert.Equal("dev-a", share.DeveloperKey);
        Assert.Null(share.LagDays);
    }

    [Fact]
    public void ReviewOverrideForUntickedDeveloper_IsOutdated()
        => AssertOutdated(Run(Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100])
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(100, "dev-b")))));

    [Fact]
    public void ReviewWhoseItemIsMarkedGone_IsOutdated()
        => AssertOutdated(Run(Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1, gone: true)
            .Bug(500, parent: 10, created: "2026-02-10")
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(100, null)))));

    [Fact]
    public void ReviewedNoDeveloperCause_HasNoShares()
    {
        var a = Run(Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100])
            .Review(Decision(ReviewOutcome.NoDeveloperCause)));

        Assert.Equal(AttributionStatus.NoDeveloperCause, a.Status);
        Assert.Equal(AttributionMethod.Review, a.Method);
        Assert.Empty(a.Shares);
    }

    [Fact]
    public void ReviewWhoseDeveloperWasUnticked_IsOutdated()
        => AssertOutdated(Run(Builder()
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10", related: [100])
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(100, null)))));

    [Fact]
    public void ReviewWhoseItemIsGone_IsOutdated()
        // Story 100 is a valid choice: one unresolvable choice must outdate the whole decision.
        => AssertOutdated(Run(Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Bug(500, parent: 10, created: "2026-02-10")
            .Review(Decision(ReviewOutcome.Attribute, new ReviewChoice(100, null), new ReviewChoice(9999, null)))));

    [Fact]
    public void Deferred_StaysInQueueWithFlag()
    {
        var a = Run(Builder().Developers("dev-a")
            .Bug(500, parent: 10, created: "2026-02-10")
            .Review(Decision(ReviewOutcome.Defer)));

        Assert.Equal(AttributionStatus.NeedsReview, a.Status);
        Assert.Equal(ReviewReason.NoRelatedStory, a.ReviewReason);
        Assert.True(a.Deferred);
    }

    [Fact]
    public void NonBugItems_GetNoAttribution()
    {
        var (s, settings) = Builder().Developers("dev-a")
            .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
            .Build();

        Assert.Empty(AttributionEngine.Run(s, settings));
    }
}
