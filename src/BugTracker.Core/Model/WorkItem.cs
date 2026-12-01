namespace BugTracker.Core.Model;

public sealed class WorkItem
{
    public int Id { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime ChangedUtc { get; set; }
    public int Rev { get; set; }
    public string AreaPath { get; set; } = "";
    public int? IterationId { get; set; }
    public string IterationPath { get; set; } = "";
    public int? ParentId { get; set; }
    public double? Estimate { get; set; }
    public string? Severity { get; set; }
    public string? Reason { get; set; }   // System.Reason
    public bool IsGone { get; set; }      // no longer a bug in this project: deleted, moved or retyped
}

public sealed record WorkItemLink(int SourceId, int TargetId, string LinkType);

public static class LinkTypes
{
    public const string Related = "System.LinkTypes.Related";
    public const string Parent = "System.LinkTypes.Hierarchy-Reverse";
    public const string Child = "System.LinkTypes.Hierarchy-Forward";
}
