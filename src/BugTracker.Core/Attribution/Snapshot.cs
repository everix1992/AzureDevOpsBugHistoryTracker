using BugTracker.Core.Model;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Attribution;

public sealed class Snapshot
{
    public required IReadOnlyDictionary<int, WorkItem> Items { get; init; }
    public required ILookup<int, WorkItemLink> LinksBySource { get; init; }
    public required ILookup<int, Revision> RevisionsByItem { get; init; }
    public required SprintCalendar Calendar { get; init; }
    public required IReadOnlySet<string> DeveloperKeys { get; init; }

    /// <summary>The effective (latest) review decision per bug id.</summary>
    public required IReadOnlyDictionary<int, ReviewDecision> Reviews { get; init; }
}
