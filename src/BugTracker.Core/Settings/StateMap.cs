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
}
