using BugTracker.Core.Model;

namespace BugTracker.Core.Settings;

public sealed class StateMap
{
    private readonly Dictionary<string, Dictionary<string, StateCategory>> _map;

    public StateMap(TrackerSettings settings)
    {
        _map = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (type, states) in settings.States)
            _map[type] = new Dictionary<string, StateCategory>(states, StringComparer.OrdinalIgnoreCase);
    }

    public StateCategory? Categorize(string workItemType, string state)
        => _map.TryGetValue(workItemType, out var states) && states.TryGetValue(state, out var c) ? c : null;

    /// <summary>The category of each revision, in the order given (which must be <see cref="Revision.Rev"/> order).
    /// An on-hold revision takes the category of the last revision before it that was not on hold, or null when there
    /// is none, so a pause during development still counts as development and one during test as past it.</summary>
    public StateCategory?[] CategorizeHistory(string workItemType, IReadOnlyList<Revision> revisionsInOrder)
    {
        var result = new StateCategory?[revisionsInOrder.Count];
        StateCategory? carried = null;
        for (var i = 0; i < result.Length; i++)
        {
            var category = Categorize(workItemType, revisionsInOrder[i].State);
            if (category != StateCategory.OnHold) carried = category;
            result[i] = carried;
        }
        return result;
    }
}
