using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Attribution;

public static class ScopeRules
{
    private const int MaxAncestorHops = 20;

    /// <summary>The first failing check, in the order Gone, IgnoredState, NotADefect, ExcludedAncestor,
    /// AreaFilter, BeforeStartDate; null when the bug is in scope. An unmapped state is never Ignored.</summary>
    public static OutOfScopeReason? Evaluate(WorkItem bug, Snapshot s, TrackerSettings settings, StateMap states)
    {
        if (bug.IsGone) return OutOfScopeReason.Gone;
        if (states.Categorize(bug.Type, bug.State) == StateCategory.Ignored) return OutOfScopeReason.IgnoredState;
        if (bug.Reason is { } reason && settings.NotADefectReasons.Contains(reason, StringComparer.OrdinalIgnoreCase))
            return OutOfScopeReason.NotADefect;
        if (HasExcludedAncestor(bug, s, settings.ExcludedAncestorIds)) return OutOfScopeReason.ExcludedAncestor;
        if (!PassesAreaFilter(bug.AreaPath, settings)) return OutOfScopeReason.AreaFilter;
        if (DateOnly.FromDateTime(bug.CreatedUtc) < settings.TrackingStartDate) return OutOfScopeReason.BeforeStartDate;
        return null;
    }

    // An id is tested before it is looked up, so an excluded parent that is not stored still excludes.
    // A gone item counts as not stored: its own id is tested but its parent is not followed.
    private static bool HasExcludedAncestor(WorkItem bug, Snapshot s, int[] excludedIds)
    {
        if (excludedIds.Contains(bug.Id)) return true;
        var seen = new HashSet<int> { bug.Id };
        var next = bug.ParentId;
        for (var hop = 0; hop < MaxAncestorHops && next is { } id && seen.Add(id); hop++)
        {
            if (excludedIds.Contains(id)) return true;
            next = s.Items.TryGetValue(id, out var item) && !item.IsGone ? item.ParentId : null;
        }
        return false;
    }

    private static bool PassesAreaFilter(string areaPath, TrackerSettings settings)
    {
        var included = settings.IncludedAreaPaths.Length == 0
                       || settings.IncludedAreaPaths.Any(entry => IsAtOrUnder(areaPath, entry));
        return included && !settings.ExcludedAreaPaths.Any(entry => IsAtOrUnder(areaPath, entry));
    }

    private static bool IsAtOrUnder(string path, string entry)
        => path.Equals(entry, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(entry + "\\", StringComparison.OrdinalIgnoreCase);
}
