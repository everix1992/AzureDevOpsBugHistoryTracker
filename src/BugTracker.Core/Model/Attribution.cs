namespace BugTracker.Core.Model;

public enum StateCategory { New, InDevelopment, Resolved, Closed, Ignored, OnHold }
public enum AttributionStatus { Attributed, NeedsReview, NoDeveloperCause, OutOfScope }
public enum AttributionMethod { Rule, Review }
public enum ReviewReason { NoRelatedStory, SeveralCandidates, NoDeveloperFound, ReviewOutdated }
public enum OutOfScopeReason { BeforeStartDate, IgnoredState, AreaFilter, ExcludedAncestor, NotADefect, Gone }

/// <param name="LagDays">Whole days from the cause's development finishing to the bug being created; null when that moment is unknown.</param>
public sealed record AttributionShare(int BugId, int CauseItemId, string DeveloperKey, int? SprintIterationId,
    double Weight, int? LagDays);

public sealed record Attribution(int BugId, AttributionStatus Status, AttributionMethod? Method, string? Rule,
    ReviewReason? ReviewReason, OutOfScopeReason? OutOfScopeReason, bool Deferred,
    int? FoundSprintIterationId, IReadOnlyList<AttributionShare> Shares);
