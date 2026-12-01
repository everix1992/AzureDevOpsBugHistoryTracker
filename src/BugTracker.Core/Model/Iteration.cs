namespace BugTracker.Core.Model;

public sealed record IterationNode(int Id, string Path, string Name, DateOnly? Start, DateOnly? Finish);

public sealed record Sprint(int IterationId, string Path, string Name, DateOnly Start, DateOnly Finish);
