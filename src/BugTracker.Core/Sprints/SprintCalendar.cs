using BugTracker.Core.Model;

namespace BugTracker.Core.Sprints;

public sealed class SprintCalendar
{
    private readonly Dictionary<int, Sprint> _byId;

    private SprintCalendar(List<Sprint> sprints)
    {
        Sprints = sprints;
        _byId = sprints.ToDictionary(s => s.IterationId);
    }

    /// <summary>Ordered by Start, then Path.</summary>
    public IReadOnlyList<Sprint> Sprints { get; }

    public static SprintCalendar Build(IEnumerable<IterationNode> nodes, string rootPath)
    {
        var dated = nodes
            .Where(n => n.Start.HasValue && n.Finish.HasValue && IsUnderRoot(n.Path, rootPath))
            .ToList();

        // A dated node with dated descendants is an archive container, not a sprint.
        var sprints = dated
            .Where(n => !dated.Any(o => o.Path.StartsWith(n.Path + "\\", StringComparison.OrdinalIgnoreCase)))
            .Select(n => new Sprint(n.Id, n.Path, n.Name, n.Start!.Value, n.Finish!.Value))
            .OrderBy(s => s.Start).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new SprintCalendar(sprints);
    }

    public Sprint? ById(int? iterationId)
        => iterationId is { } id && _byId.TryGetValue(id, out var s) ? s : null;

    /// <summary>The sprint for an iteration as a work item or revision records it: by id when there is one, else by
    /// path, else by the path's last segment when exactly one sprint has that name. Some organisations return no
    /// iteration id, and finished sprints get moved under an archive iteration without being renamed, so an old
    /// revision's path can name a sprint whose path has since changed. Null when nothing matches.</summary>
    public Sprint? ForIteration(int? iterationId, string iterationPath)
    {
        if (ById(iterationId) is { } byId) return byId;
        if (string.IsNullOrWhiteSpace(iterationPath)) return null;
        if (Sprints.FirstOrDefault(s => s.Path.Equals(iterationPath, StringComparison.OrdinalIgnoreCase)) is { } byPath)
            return byPath;
        var name = iterationPath[(iterationPath.LastIndexOf('\\') + 1)..];
        var named = Sprints.Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    public Sprint? Containing(DateTime utc)
    {
        var date = DateOnly.FromDateTime(utc);
        Sprint? best = null;
        foreach (var s in Sprints)
            if (s.Start <= date && date <= s.Finish && (best is null || s.Start >= best.Start))
                best = s;
        return best;
    }

    private static bool IsUnderRoot(string path, string root)
        => root.Length == 0
           || path.Equals(root, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
}
