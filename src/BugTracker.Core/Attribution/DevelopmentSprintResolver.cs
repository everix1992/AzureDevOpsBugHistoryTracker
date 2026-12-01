using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Attribution;

public sealed record DevelopmentSprint(Sprint? Sprint, DateTime? DevFinishedUtc);

public static class DevelopmentSprintResolver
{
    public static DevelopmentSprint Resolve(WorkItem item, IEnumerable<Revision> revisions,
        StateMap states, SprintCalendar calendar)
    {
        var ordered = revisions.OrderBy(r => r.Rev).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            var before = states.Categorize(item.Type, ordered[i - 1].State);
            var after = states.Categorize(item.Type, ordered[i].State);
            if (before == StateCategory.InDevelopment && after is StateCategory.Resolved or StateCategory.Closed)
            {
                var sprint = calendar.ById(ordered[i - 1].IterationId) ?? calendar.Containing(ordered[i].ChangedUtc);
                return new DevelopmentSprint(sprint, ordered[i].ChangedUtc);
            }
        }
        return new DevelopmentSprint(calendar.ById(item.IterationId), null);
    }
}
