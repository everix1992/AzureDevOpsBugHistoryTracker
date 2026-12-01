using BugTracker.Core.Attribution;
using BugTracker.Core.Model;
using static BugTracker.Core.Tests.SnapshotBuilder;

namespace BugTracker.Core.Tests;

public class CandidateRulesTests
{
    private static SnapshotBuilder Builder() => new SnapshotBuilder()
        .Sprint(1, "2026-01", "2026-01-01", "2026-01-31").Sprint(2, "2026-02", "2026-02-01", "2026-02-28")
        .Developers("dev-a", "dev-b")
        .Feature(10).Feature(11);

    private static Model.Attribution Run(SnapshotBuilder builder)
    {
        var (s, settings) = builder.Build();
        return Assert.Single(AttributionEngine.Run(s, settings), a => a.BugId == 500);
    }

    private static void AssertNeedsReview(Model.Attribution a, ReviewReason reason)
    {
        Assert.Equal(AttributionStatus.NeedsReview, a.Status);
        Assert.Equal(reason, a.ReviewReason);
        Assert.Empty(a.Shares);
    }

    private static void AssertAttributedTo(Model.Attribution a, int storyId, string rule)
    {
        Assert.Equal(AttributionStatus.Attributed, a.Status);
        Assert.Equal(AttributionMethod.Rule, a.Method);
        Assert.Equal(rule, a.Rule);
        var share = Assert.Single(a.Shares);
        Assert.Equal(storyId, share.CauseItemId);
        Assert.Equal(1.0, share.Weight);
    }

    [Fact]
    public void StoryCreatedAfterBug_IsDropped()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-02-15", devBy: ["dev-a"], devSprint: 2)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100])),
            ReviewReason.NoRelatedStory);

    [Fact]
    public void CreatedBeforeRuleOff_KeepsLaterStoryAsCandidate()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-02-15", devBy: ["dev-a"], devSprint: 2)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100])
                .Settings(x => x with { RequireCreatedBeforeBug = false })),
            ReviewReason.NoDeveloperFound);

    [Fact]
    public void TwoStories_OneUnderBugsParent_UsesSameParentRule()
        => AssertAttributedTo(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Story(101, parent: 11, created: "2026-01-05", devBy: ["dev-b"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100, 101])),
            100, "single-after-same-parent");

    [Fact]
    public void SameParentRuleOff_NeedsReview()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Story(101, parent: 11, created: "2026-01-05", devBy: ["dev-b"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100, 101])
                .Settings(x => x with { PreferSameParent = false })),
            ReviewReason.SeveralCandidates);

    [Fact]
    public void TwoStoriesSameParent_NeedsReview()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Story(101, parent: 10, created: "2026-01-05", devBy: ["dev-b"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100, 101])),
            ReviewReason.SeveralCandidates);

    [Fact]
    public void NoRelatedLinks_NeedsReview()
        // Story 100 shares the bug's parent but is not linked, so it must not be picked up.
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10")),
            ReviewReason.NoRelatedStory);

    [Fact]
    public void OnlyRelatedToBug_NeedsReview()
        => AssertNeedsReview(Run(Builder()
                .Bug(501, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [501])),
            ReviewReason.NoRelatedStory);

    [Fact]
    public void IgnoredStory_IsDropped()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1, state: Discarded)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100])),
            ReviewReason.NoRelatedStory);

    [Fact]
    public void SingleStoryWithoutDeveloper_NeedsReview()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["qa-a"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100])),
            ReviewReason.NoDeveloperFound);

    [Fact]
    public void RelatedLinkToMissingItem_IsIgnored()
        => AssertAttributedTo(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100, 9999])),
            100, "single-related-story");

    [Fact]
    public void DuplicateRelatedLinks_CountOnce()
        => AssertAttributedTo(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100, 100])),
            100, "single-related-story");

    [Fact]
    public void GoneStory_IsNotACandidate()
        => AssertNeedsReview(Run(Builder()
                .Story(100, parent: 10, created: "2026-01-05", devBy: ["dev-a"], devSprint: 1, gone: true)
                .Bug(500, parent: 10, created: "2026-02-10", related: [100])),
            ReviewReason.NoRelatedStory);
}
