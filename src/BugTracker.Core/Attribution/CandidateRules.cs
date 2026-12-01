using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Attribution;

/// <summary>Either <see cref="StoryId"/> and <see cref="Rule"/> are set (the bug is attributed to that story),
/// or only <see cref="Reason"/> is (the bug needs review).</summary>
public sealed record RuleOutcome(int? StoryId, string? Rule, ReviewReason? Reason);

public static class CandidateRules
{
    private const string SingleRelatedStory = "single-related-story";
    private const string SingleAfterSameParent = "single-after-same-parent";

    public static RuleOutcome Evaluate(WorkItem bug, Snapshot s, TrackerSettings settings, StateMap states)
    {
        var candidates = s.LinksBySource[bug.Id]
            .Where(l => l.LinkType == LinkTypes.Related)
            .Select(l => l.TargetId)
            .Distinct()
            .Select(id => s.Items.GetValueOrDefault(id))
            .OfType<WorkItem>()
            .Where(i => !i.IsGone && settings.StoryTypes.Contains(i.Type, StringComparer.OrdinalIgnoreCase))
            .Where(i => states.Categorize(i.Type, i.State) != StateCategory.Ignored)
            .Where(i => !settings.RequireCreatedBeforeBug || i.CreatedUtc < bug.CreatedUtc)
            .ToList();
        if (candidates.Count == 0) return NeedsReview(ReviewReason.NoRelatedStory);

        var rule = SingleRelatedStory;
        if (candidates.Count > 1)
        {
            if (!settings.PreferSameParent) return NeedsReview(ReviewReason.SeveralCandidates);
            candidates = candidates.Where(i => bug.ParentId is { } parent && i.ParentId == parent).ToList();
            if (candidates.Count != 1) return NeedsReview(ReviewReason.SeveralCandidates);
            rule = SingleAfterSameParent;
        }

        var story = candidates[0];
        var developers = DeveloperResolver.Resolve(story.Type, s.RevisionsByItem[story.Id], states, s.DeveloperKeys,
            bug.CreatedUtc);
        return developers.Count == 0 ? NeedsReview(ReviewReason.NoDeveloperFound) : new RuleOutcome(story.Id, rule, null);
    }

    private static RuleOutcome NeedsReview(ReviewReason reason) => new(null, null, reason);
}
