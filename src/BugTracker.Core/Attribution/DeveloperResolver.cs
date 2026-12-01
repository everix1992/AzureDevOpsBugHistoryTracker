using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Attribution;

public static class DeveloperResolver
{
    /// <summary>Distinct developer-list assignees of in-development revisions, in order of first appearance.
    /// Revisions after <paramref name="cutoffUtc"/> are ignored; one exactly at it counts.</summary>
    public static IReadOnlyList<string> Resolve(string workItemType, IEnumerable<Revision> revisions,
        StateMap states, IReadOnlySet<string> developerKeys, DateTime? cutoffUtc = null)
    {
        var result = new List<string>();
        foreach (var r in revisions.OrderBy(r => r.Rev))
        {
            if (cutoffUtc is { } cutoff && r.ChangedUtc > cutoff) continue;
            if (states.Categorize(workItemType, r.State) != StateCategory.InDevelopment) continue;
            if (r.AssignedToKey is { } key && developerKeys.Contains(key) && !result.Contains(key))
                result.Add(key);
        }
        return result;
    }
}
