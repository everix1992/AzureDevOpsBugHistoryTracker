using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Engine;

public sealed record DevelopmentSprint(Sprint? Sprint, DateTime? DevFinishedUtc);

public static class DevelopmentSprintResolver
{
    public static DevelopmentSprint Resolve(WorkItem item, IEnumerable<Revision> revisions,
        StateMap states, SprintCalendar calendar)
    {
        var ordered = revisions.OrderBy(r => r.Rev).ToList();
        var categories = states.CategorizeHistory(item.Type, ordered);
        for (var i = 1; i < ordered.Count; i++)
        {
            var before = categories[i - 1];
            var after = categories[i];
            if (before == StateCategory.InDevelopment && after is StateCategory.Resolved or StateCategory.Closed)
            {
                var last = ordered[i - 1];
                var sprint = calendar.ForIteration(last.IterationId, last.IterationPath)
                             ?? calendar.Containing(ordered[i].ChangedUtc);
                return new DevelopmentSprint(sprint, ordered[i].ChangedUtc);
            }
        }
        return new DevelopmentSprint(calendar.ForIteration(item.IterationId, item.IterationPath), null);
    }
}
