using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Engine;

public static class DeveloperResolver
{
    /// <summary>Distinct developer-list assignees of in-development revisions, in order of first appearance.
    /// Revisions after <paramref name="cutoffUtc"/> are ignored; one exactly at it counts.</summary>
    public static IReadOnlyList<string> Resolve(string workItemType, IEnumerable<Revision> revisions,
        StateMap states, IReadOnlySet<string> developerKeys, DateTime? cutoffUtc = null)
    {
        var result = new List<string>();
        var ordered = revisions.OrderBy(r => r.Rev).ToList();
        var categories = states.CategorizeHistory(workItemType, ordered);
        for (var i = 0; i < ordered.Count; i++)
        {
            var r = ordered[i];
            if (cutoffUtc is { } cutoff && r.ChangedUtc > cutoff) continue;
            if (categories[i] != StateCategory.InDevelopment) continue;
            if (r.AssignedToKey is { } key && developerKeys.Contains(key) && !result.Contains(key))
                result.Add(key);
        }
        return result;
    }
}
