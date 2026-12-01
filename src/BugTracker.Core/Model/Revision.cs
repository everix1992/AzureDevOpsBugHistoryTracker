namespace BugTracker.Core.Model;

public sealed record Revision(int WorkItemId, int Rev, DateTime ChangedUtc, string State,
                              string? AssignedToKey, int? IterationId, string IterationPath, double? Estimate);
