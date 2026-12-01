using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Attribution;

public static class AttributionEngine
{
    /// <summary>One attribution per bug-type item, ordered by bug id. Scope is checked first; a review decision
    /// then always wins over the automatic rules. <c>Method</c> is null unless the bug was settled: attributed,
    /// or reviewed as having no developer cause.</summary>
    public static IReadOnlyList<Model.Attribution> Run(Snapshot s, TrackerSettings settings)
    {
        var states = new StateMap(settings);
        var bugTypes = new HashSet<string>(settings.BugTypes, StringComparer.OrdinalIgnoreCase);
        return s.Items.Values
            .Where(i => bugTypes.Contains(i.Type))
            .OrderBy(i => i.Id)
            .Select(bug => Attribute(bug, s, settings, states))
            .ToList();
    }

    private static Model.Attribution Attribute(WorkItem bug, Snapshot s, TrackerSettings settings, StateMap states)
    {
        var found = s.Calendar.Containing(bug.CreatedUtc)?.IterationId;

        if (ScopeRules.Evaluate(bug, s, settings, states) is { } outOfScope)
            return new(bug.Id, AttributionStatus.OutOfScope, null, null, null, outOfScope, false, found, []);

        if (!s.Reviews.TryGetValue(bug.Id, out var review))
            return FromRules(bug, s, settings, states, found);

        return review.Outcome switch
        {
            ReviewOutcome.Attribute => FromReview(bug, review, s, states, found),
            ReviewOutcome.NoDeveloperCause => new(bug.Id, AttributionStatus.NoDeveloperCause, AttributionMethod.Review,
                null, null, null, false, found, []),
            ReviewOutcome.Defer => MarkDeferred(FromRules(bug, s, settings, states, found)),
            _ => throw new InvalidOperationException($"Unknown review outcome {review.Outcome}."),
        };
    }

    private static Model.Attribution MarkDeferred(Model.Attribution a)
        => a.Status == AttributionStatus.NeedsReview ? a with { Deferred = true } : a;

    private static Model.Attribution FromRules(WorkItem bug, Snapshot s, TrackerSettings settings, StateMap states,
        int? found)
    {
        var outcome = CandidateRules.Evaluate(bug, s, settings, states);
        if (outcome.Reason is { } reason)
            return NeedsReview(bug, reason, found);

        var story = s.Items[outcome.StoryId!.Value];
        var shares = Shares(bug, [(story, DevelopersOf(story, bug, s, states))], s, states);
        return new(bug.Id, AttributionStatus.Attributed, AttributionMethod.Rule, outcome.Rule, null, null, false, found,
            shares);
    }

    private static Model.Attribution FromReview(WorkItem bug, ReviewDecision review, Snapshot s, StateMap states,
        int? found)
    {
        var causes = new List<(WorkItem Item, IReadOnlyList<string> Developers)>();
        foreach (var choice in review.Choices)
        {
            if (!s.Items.TryGetValue(choice.ItemId, out var item) || item.IsGone)
                return NeedsReview(bug, ReviewReason.ReviewOutdated, found);

            IReadOnlyList<string> developers = choice.DeveloperKey is { } key
                ? s.DeveloperKeys.Contains(key) ? [key] : []
                : DevelopersOf(item, bug, s, states);
            if (developers.Count == 0)
                return NeedsReview(bug, ReviewReason.ReviewOutdated, found);
            causes.Add((item, developers));
        }

        // An Attribute decision with no choices cannot produce shares that sum to 1.
        if (causes.Count == 0)
            return NeedsReview(bug, ReviewReason.ReviewOutdated, found);

        return new(bug.Id, AttributionStatus.Attributed, AttributionMethod.Review, null, null, null, false, found,
            Shares(bug, causes, s, states));
    }

    private static Model.Attribution NeedsReview(WorkItem bug, ReviewReason reason, int? found)
        => new(bug.Id, AttributionStatus.NeedsReview, null, null, reason, null, false, found, []);

    // The bug's creation is the cut-off: someone who first held the item after the bug was raised cannot have caused it.
    private static IReadOnlyList<string> DevelopersOf(WorkItem item, WorkItem bug, Snapshot s, StateMap states)
        => DeveloperResolver.Resolve(item.Type, s.RevisionsByItem[item.Id], states, s.DeveloperKeys, bug.CreatedUtc);

    private static List<AttributionShare> Shares(WorkItem bug,
        IReadOnlyList<(WorkItem Item, IReadOnlyList<string> Developers)> causes, Snapshot s, StateMap states)
    {
        var shares = new List<AttributionShare>();
        var itemWeight = 1.0 / causes.Count;
        foreach (var (item, developers) in causes)
        {
            var development = DevelopmentSprintResolver.Resolve(item, s.RevisionsByItem[item.Id], states, s.Calendar);
            int? lagDays = development.DevFinishedUtc is { } finished
                ? Math.Max(0, (bug.CreatedUtc - finished).Days)
                : null;
            foreach (var developer in developers)
                shares.Add(new AttributionShare(bug.Id, item.Id, developer, development.Sprint?.IterationId,
                    itemWeight / developers.Count, lagDays));
        }
        return shares;
    }
}
