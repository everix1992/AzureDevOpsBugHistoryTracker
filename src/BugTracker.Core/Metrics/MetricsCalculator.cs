using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Metrics;

public static class MetricsCalculator
{
    private const double PercentileTolerance = 1e-9;

    public static MetricsResult Compute(IReadOnlyList<Attribution> attributions, SprintCalendar calendar,
        IReadOnlyList<Person> people, TrackerSettings settings, MetricsQuery query, DateOnly today)
    {
        var window = query.FollowUpDays;

        var charted = calendar.Sprints
            .Where(s => s.Start >= settings.TrackingStartDate && s.Start <= today)
            .ToList();
        var provisional = window is null
            ? charted.TakeLast(Math.Max(0, settings.ProvisionalSprintCount)).Select(s => s.IterationId).ToHashSet()
            : [];

        // Iteration ids need not follow sprint dates, so the range is by position in the calendar's date order.
        var position = calendar.Sprints.Select((s, i) => (s.IterationId, i)).ToDictionary(x => x.IterationId, x => x.i);
        var from = query.FromSprintId is null ? 0 : position.GetValueOrDefault(query.FromSprintId.Value, -1);
        var to = query.ToSprintId is null ? calendar.Sprints.Count - 1 : position.GetValueOrDefault(query.ToSprintId.Value, -1);
        var inRange = charted
            .Where(s => from >= 0 && to >= 0 && position[s.IterationId] >= from && position[s.IterationId] <= to)
            .ToList();
        var shown = window is { } n ? inRange.Where(s => s.Finish.AddDays(n) <= today).ToList() : inRange;
        var hidden = inRange.Count - shown.Count;
        var shownIds = shown.Select(s => s.IterationId).ToHashSet();

        var developers = people
            .Where(p => p.IsDeveloper && (p.IsActive || query.IncludeInactive)
                        && (query.DeveloperKeys is null || query.DeveloperKeys.Contains(p.Key)))
            .ToList();
        var developerKeys = developers.Select(d => d.Key).ToHashSet();

        var perSprint = new Dictionary<(string Dev, int Sprint), double>();
        var reviewed = new Dictionary<string, double>();
        var before = new Dictionary<string, double>();
        double noSprint = 0;

        foreach (var a in attributions.Where(a => a.Status == AttributionStatus.Attributed && PassesFilter(a, query.Filter)))
        {
            foreach (var share in a.Shares.Where(s => developerKeys.Contains(s.DeveloperKey)))
            {
                if (window is { } w && (share.LagDays is not { } lag || lag > w)) continue;

                var sprint = calendar.ById(share.SprintIterationId);
                if (sprint is null || sprint.Start > today) { noSprint += share.Weight; continue; }
                if (sprint.Start < settings.TrackingStartDate)
                {
                    Add(before, share.DeveloperKey, share.Weight);
                    continue;
                }
                if (!shownIds.Contains(sprint.IterationId)) continue;

                var key = (share.DeveloperKey, sprint.IterationId);
                perSprint[key] = perSprint.GetValueOrDefault(key) + share.Weight;
                if (a.Method == AttributionMethod.Review) Add(reviewed, share.DeveloperKey, share.Weight);
            }
        }

        var series = developers.Select(d => new DeveloperSeries(d.Key, d.DisplayName, d.IsMe,
            WithRolling(shown.Select(s => (s.IterationId, perSprint.GetValueOrDefault((d.Key, s.IterationId)))).ToList())))
            .ToList();

        var teamMedian = WithRolling(shown
            .Select(s => (s.IterationId, Median(developers.Select(d => perSprint.GetValueOrDefault((d.Key, s.IterationId))))))
            .ToList());

        var comparison = developers.Select(d => new ComparisonRow(d.Key, d.DisplayName, d.IsMe,
            shown.Sum(s => perSprint.GetValueOrDefault((d.Key, s.IterationId))),
            reviewed.GetValueOrDefault(d.Key), before.GetValueOrDefault(d.Key))).ToList();

        var coverage = shown.Select(s => new CoverageRow(s.IterationId,
            Count(attributions, s.IterationId, AttributionStatus.Attributed),
            Count(attributions, s.IterationId, AttributionStatus.NeedsReview),
            Count(attributions, s.IterationId, AttributionStatus.NoDeveloperCause),
            Count(attributions, s.IterationId, AttributionStatus.OutOfScope))).ToList();

        return new MetricsResult(
            shown.Select(s => new SprintRef(s.IterationId, s.Name, s.Start, s.Finish, provisional.Contains(s.IterationId))).ToList(),
            series, teamMedian, comparison, Median(comparison.Select(c => c.Bugs)), coverage, noSprint,
            CountAwaitingReview(attributions, calendar, shown), ComputeLag(attributions), hidden);
    }

    private static bool PassesFilter(Attribution a, MethodFilter filter) => filter switch
    {
        MethodFilter.AutomaticOnly => a.Method == AttributionMethod.Rule,
        MethodFilter.ReviewedOnly => a.Method == AttributionMethod.Review,
        _ => true,
    };

    private static void Add(Dictionary<string, double> map, string key, double value)
        => map[key] = map.GetValueOrDefault(key) + value;

    private static int Count(IReadOnlyList<Attribution> attributions, int sprintId, AttributionStatus status)
        => attributions.Count(a => a.Status == status && a.FoundSprintIterationId == sprintId);

    private static int CountAwaitingReview(IReadOnlyList<Attribution> attributions, SprintCalendar calendar,
        IReadOnlyList<Sprint> shown)
    {
        var firstStart = shown.Count > 0 ? shown[0].Start : (DateOnly?)null;
        return attributions.Count(a =>
        {
            if (a.Status != AttributionStatus.NeedsReview) return false;
            var found = calendar.ById(a.FoundSprintIterationId);
            return found is null || (firstStart is { } start && found.Start >= start);
        });
    }

    private static IReadOnlyList<SprintPoint> WithRolling(IReadOnlyList<(int SprintId, double Bugs)> values)
        => values.Select((v, i) => new SprintPoint(v.SprintId, v.Bugs,
            i < 2 ? null : (values[i].Bugs + values[i - 1].Bugs + values[i - 2].Bugs) / 3)).ToList();

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return 0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    private static LagStats ComputeLag(IReadOnlyList<Attribution> attributions)
    {
        var attributed = attributions.Where(a => a.Status == AttributionStatus.Attributed).ToList();
        var known = attributed.SelectMany(a => a.Shares).Where(s => s.LagDays.HasValue)
            .OrderBy(s => s.LagDays!.Value).ToList();
        var unknown = attributed.SelectMany(a => a.Shares).Where(s => s.LagDays is null).Sum(s => s.Weight);
        var bugs = attributed.Count(a => a.Shares.Any(s => s.LagDays.HasValue));
        var total = known.Sum(s => s.Weight);
        return new LagStats(bugs, Percentile(known, total, 0.5), Percentile(known, total, 0.8), unknown);
    }

    private static int? Percentile(IReadOnlyList<AttributionShare> sortedKnown, double total, double p)
    {
        if (sortedKnown.Count == 0) return null;
        var target = p * total - PercentileTolerance;
        double cumulative = 0;
        foreach (var share in sortedKnown)
        {
            cumulative += share.Weight;
            if (cumulative >= target) return share.LagDays;
        }
        return sortedKnown[^1].LagDays;
    }
}
