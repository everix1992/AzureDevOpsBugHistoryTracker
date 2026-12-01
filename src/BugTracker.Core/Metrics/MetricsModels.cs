namespace BugTracker.Core.Metrics;

public enum MethodFilter { All, AutomaticOnly, ReviewedOnly }

public sealed record MetricsQuery(int? FromSprintId, int? ToSprintId, IReadOnlyList<string>? DeveloperKeys,
    MethodFilter Filter, bool IncludeInactive, int? FollowUpDays);

public sealed record LagStats(int Bugs, int? MedianDays, int? P80Days, double UnknownLagBugs);

public sealed record SprintRef(int SprintId, string Name, DateOnly Start, DateOnly Finish, bool Provisional);

public sealed record SprintPoint(int SprintId, double Bugs, double? Rolling3);

public sealed record DeveloperSeries(string DeveloperKey, string DisplayName, bool IsMe, IReadOnlyList<SprintPoint> Points);

/// <param name="ReviewedBugs">The part of Bugs that came from review.</param>
public sealed record ComparisonRow(string DeveloperKey, string DisplayName, bool IsMe, double Bugs,
    double ReviewedBugs, double BeforeTracking);

public sealed record CoverageRow(int SprintId, int Attributed, int AwaitingReview, int NoDeveloperCause, int OutOfScope);

public sealed record MetricsResult(IReadOnlyList<SprintRef> Sprints, IReadOnlyList<DeveloperSeries> Series,
    IReadOnlyList<SprintPoint> TeamMedian, IReadOnlyList<ComparisonRow> Comparison, double MedianBugs,
    IReadOnlyList<CoverageRow> Coverage, double NoSprintBugs,
    int AwaitingReview, LagStats Lag, int SprintsHiddenAsTooYoung);
