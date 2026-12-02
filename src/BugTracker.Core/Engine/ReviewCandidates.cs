using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Engine;

public sealed record CandidateFact(int ItemId, string Type, string Title, string State, string Source,
    bool SameParentAsBug, bool CreatedBeforeBug, int? DaysFromDevFinishToBug,
    IReadOnlyList<string> DeveloperKeys, int? SprintIterationId);

public static class ReviewCandidates
{
    public const string RelatedStory = "RelatedStory", RelatedBug = "RelatedBug", SiblingStory = "SiblingStory",
        Lookup = "Lookup";

    /// <summary>Related stories, then related bugs, then sibling stories finished before the bug was created (most
    /// recently finished first). Nothing is filtered by the attribution rules: the facts show why a rule would drop an item.</summary>
    public static IReadOnlyList<CandidateFact> For(WorkItem bug, Snapshot s, TrackerSettings settings)
    {
        var storyTypes = new HashSet<string>(settings.StoryTypes, StringComparer.OrdinalIgnoreCase);
        var bugTypes = new HashSet<string>(settings.BugTypes, StringComparer.OrdinalIgnoreCase);
        var states = new StateMap(settings);

        var related = s.LinksBySource[bug.Id]
            .Where(l => l.LinkType == LinkTypes.Related)
            .Select(l => l.TargetId)
            .Distinct()
            .Where(id => id != bug.Id)
            .Select(id => s.Items.GetValueOrDefault(id))
            .OfType<WorkItem>()
            .ToList();
        var stories = related.Where(i => storyTypes.Contains(i.Type)).Select(i => (Item: i, Source: RelatedStory));
        var bugs = related.Where(i => bugTypes.Contains(i.Type)).Select(i => (Item: i, Source: RelatedBug));

        var listed = new HashSet<int>(related.Select(i => i.Id));
        var siblings = bug.ParentId is { } parent
            ? s.Items.Values
                .Where(i => storyTypes.Contains(i.Type) && i.ParentId == parent && !listed.Contains(i.Id))
                .Select(i => (Item: i, Finished: DevFinished(i, s, states)))
                .Where(x => x.Finished is { } finished && finished < bug.CreatedUtc)
                .OrderByDescending(x => x.Finished)
                .ThenBy(x => x.Item.Id)
                .Select(x => (x.Item, Source: SiblingStory))
            : [];

        return stories.Concat(bugs).Concat(siblings)
            .Select(x => Describe(bug, x.Item, x.Source, s, settings))
            .ToList();
    }

    public static CandidateFact Describe(WorkItem bug, WorkItem item, string source, Snapshot s, TrackerSettings settings)
    {
        var states = new StateMap(settings);
        var development = DevelopmentSprintResolver.Resolve(item, s.RevisionsByItem[item.Id], states, s.Calendar);
        int? days = development.DevFinishedUtc is { } finished ? (bug.CreatedUtc - finished).Days : null;
        var developers = DeveloperResolver.Resolve(item.Type, s.RevisionsByItem[item.Id], states, s.DeveloperKeys,
            bug.CreatedUtc);
        return new CandidateFact(item.Id, item.Type, item.Title, item.State, source,
            bug.ParentId is { } parent && item.ParentId == parent, item.CreatedUtc < bug.CreatedUtc, days, developers,
            development.Sprint?.IterationId);
    }

    private static DateTime? DevFinished(WorkItem item, Snapshot s, StateMap states)
        => DevelopmentSprintResolver.Resolve(item, s.RevisionsByItem[item.Id], states, s.Calendar).DevFinishedUtc;
}
