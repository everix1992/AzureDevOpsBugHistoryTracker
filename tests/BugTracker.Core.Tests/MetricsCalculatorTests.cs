using BugTracker.Core.Metrics;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Tests;

public class MetricsCalculatorTests
{
    private const string DevA = "dev-a@example.test";
    private static readonly DateOnly Today = new(2026, 5, 20);
    private static int _bug;

    private static SprintCalendar Calendar()
    {
        var nodes = new List<IterationNode>();
        for (var m = 1; m <= 6; m++)
            nodes.Add(new IterationNode(m, $@"Demo\2026-0{m}", $"2026-0{m}",
                new DateOnly(2026, m, 1), new DateOnly(2026, m, DateTime.DaysInMonth(2026, m))));
        return SprintCalendar.Build(nodes, "Demo");
    }

    private static TrackerSettings Settings() => new() { TrackingStartDate = new DateOnly(2026, 2, 1) };

    private static Person P(string key, bool dev = true, bool active = true, bool me = false)
        => new() { Key = key, DisplayName = key, IsDeveloper = dev, IsActive = active, IsMe = me };

    private static List<Person> People() => [P(DevA), P("dev-b@example.test")];

    private static MetricsQuery Q(MethodFilter f = MethodFilter.All, int? from = null, int? to = null,
        bool inactive = false, int? follow = null) => new(from, to, null, f, inactive, follow);

    private static AttributionShare S(string dev, int? sprint, double w = 1, int? lag = 1)
        => new(0, 1, dev, sprint, w, lag);

    private static Attribution A(AttributionMethod method, params AttributionShare[] shares)
        => new(++_bug, AttributionStatus.Attributed, method, null, null, null, false, null, shares);

    private static Attribution St(AttributionStatus status, int? found)
        => new(++_bug, status, null, null, null, null, false, found, []);

    private static MetricsResult Run(IReadOnlyList<Attribution> a, MetricsQuery? q = null, List<Person>? people = null)
        => MetricsCalculator.Compute(a, Calendar(), people ?? People(), Settings(), q ?? Q(), Today);

    private static double[] Points(MetricsResult r, string dev)
        => r.Series.Single(s => s.DeveloperKey == dev).Points.Select(p => p.Bugs).ToArray();

    [Fact]
    public void ChartedSprints_StartAtTrackingStart_AndStopAtToday()
        => Assert.Equal([2, 3, 4, 5], Run([]).Sprints.Select(s => s.SprintId));

    [Fact]
    public void LastTwoChartedSprints_AreProvisional()
        => Assert.Equal([4, 5], Run([]).Sprints.Where(s => s.Provisional).Select(s => s.SprintId));

    [Fact]
    public void Bugs_AreSummedShareWeights()
    {
        var r = Run([A(AttributionMethod.Rule, S(DevA, 3, 1.0)), A(AttributionMethod.Rule, S(DevA, 3, 0.5))]);
        Assert.Equal(1.5, r.Series.Single(s => s.DeveloperKey == DevA).Points.Single(p => p.SprintId == 3).Bugs, 9);
    }

    [Fact]
    public void DeveloperWithNoShares_GetsZeroPoints()
    {
        var r = Run([A(AttributionMethod.Rule, S(DevA, 3))]);
        Assert.Equal([0, 0, 0, 0], Points(r, "dev-b@example.test"));
    }

    [Fact]
    public void Rolling3_IsNullUntilThreeSprints()
    {
        var a = new List<Attribution>();
        for (var i = 0; i < 3; i++)
        {
            a.Add(A(AttributionMethod.Rule, S(DevA, 2)));
            a.Add(A(AttributionMethod.Rule, S(DevA, 4)));
        }
        var r = Run(a);
        Assert.Equal(new double?[] { null, null, 2, 1 },
            r.Series.Single(s => s.DeveloperKey == DevA).Points.Select(p => p.Rolling3).ToArray());
    }

    [Fact]
    public void SharesBeforeTrackingStart_GoToBeforeTracking()
    {
        var r = Run([A(AttributionMethod.Rule, S(DevA, 1))]);
        var row = r.Comparison.Single(c => c.DeveloperKey == DevA);
        Assert.Equal(1, row.BeforeTracking, 9);
        Assert.Equal(0, row.Bugs, 9);
    }

    [Fact]
    public void SharesWithoutSprint_GoToNoSprintBugs()
        => Assert.Equal(0.5, Run([A(AttributionMethod.Rule, S(DevA, null, 0.5))]).NoSprintBugs, 9);

    [Fact]
    public void SharesInUnknownSprint_GoToNoSprintBugs()
        => Assert.Equal(0.5, Run([A(AttributionMethod.Rule, S(DevA, 9999, 0.5))]).NoSprintBugs, 9);

    [Fact]
    public void SharesInFutureSprint_GoToNoSprintBugs()
    {
        var r = Run([A(AttributionMethod.Rule, S(DevA, 6, 1))]);
        Assert.Equal(1, r.NoSprintBugs, 9);
        Assert.DoesNotContain(r.Sprints, s => s.SprintId == 6);
    }

    private static List<Attribution> Mixed() =>
        [A(AttributionMethod.Rule, S(DevA, 3)), A(AttributionMethod.Review, S(DevA, 3))];

    [Theory]
    [InlineData(MethodFilter.All, 2)]
    [InlineData(MethodFilter.AutomaticOnly, 1)]
    [InlineData(MethodFilter.ReviewedOnly, 1)]
    public void Filter_SelectsByMethod(MethodFilter f, double expected)
        => Assert.Equal(expected, Run(Mixed(), Q(f)).Comparison.Single(c => c.DeveloperKey == DevA).Bugs, 9);

    [Fact]
    public void Comparison_ReportsReviewedBugs()
    {
        var row = Run(Mixed()).Comparison.Single(c => c.DeveloperKey == DevA);
        Assert.Equal(2, row.Bugs, 9);
        Assert.Equal(1, row.ReviewedBugs, 9);
    }

    [Fact]
    public void FollowUp_CountsOnlySharesWithinWindow()
    {
        var r = Run([A(AttributionMethod.Rule, S(DevA, 2, 1, 10)), A(AttributionMethod.Rule, S(DevA, 2, 1, 75))],
            Q(follow: 60));
        Assert.Equal(1, r.Series.Single(s => s.DeveloperKey == DevA).Points.Single(p => p.SprintId == 2).Bugs, 9);
    }

    [Fact]
    public void FollowUp_HidesSprintsYoungerThanWindow()
    {
        var r = Run([], Q(follow: 60));
        Assert.Equal([2], r.Sprints.Select(s => s.SprintId));
        Assert.Equal(3, r.SprintsHiddenAsTooYoung);
        Assert.DoesNotContain(r.Sprints, s => s.Provisional);
    }

    private static Attribution Bug(params int?[] lags)
        => A(AttributionMethod.Rule, lags.Select(l => S(DevA, 3, 1.0 / lags.Length, l)).ToArray());

    [Fact]
    public void Lag_ReportsMedianAndP80()
        => Assert.Equal(new LagStats(5, 3, 4, 0), Run([Bug(1), Bug(2), Bug(3), Bug(4), Bug(100)]).Lag);

    [Fact]
    public void Lag_CountsEachBugOnceHoweverSplit()
    {
        var a = Enumerable.Range(0, 8).Select(_ => Bug(1)).ToList();
        a.Add(Bug(100, 100, 100, 100, 100, 100));
        a.Add(Bug(100, 100, 100, 100, 100, 100));
        Assert.Equal(new LagStats(10, 1, 1, 0), Run(a).Lag);
    }

    [Fact]
    public void Lag_ReportsUnknownSeparately()
        => Assert.Equal(new LagStats(1, 5, 5, 1), Run([Bug(5), Bug((int?)null)]).Lag);

    [Fact]
    public void Lag_IsNullWithoutShares()
        => Assert.Equal(new LagStats(0, null, null, 0), Run([]).Lag);

    [Fact]
    public void FollowUp_ExcludesUnknownLag()
    {
        var a = new[] { A(AttributionMethod.Rule, S(DevA, 2, 1, null)) };
        Assert.Equal(0, Points(Run(a, Q(follow: 60)), DevA)[0], 9);
        Assert.Equal(1, Points(Run(a), DevA)[0], 9);
    }

    [Fact]
    public void AwaitingReview_CountsFromFirstChartedSprint()
    {
        var a = new[]
        {
            St(AttributionStatus.NeedsReview, 1), St(AttributionStatus.NeedsReview, 3),
            St(AttributionStatus.NeedsReview, 5), St(AttributionStatus.NeedsReview, null),
        };
        Assert.Equal(3, Run(a).AwaitingReview);
    }

    [Fact]
    public void InactiveDevelopers_AreHiddenByDefault()
    {
        var people = People();
        people.Add(P("dev-c@example.test", active: false));
        Assert.DoesNotContain(Run([], null, people).Series, s => s.DeveloperKey == "dev-c@example.test");
        Assert.Contains(Run([], Q(inactive: true), people).Series, s => s.DeveloperKey == "dev-c@example.test");
    }

    [Fact]
    public void Median_AveragesMiddleTwo()
    {
        var people = new List<Person> { P("a"), P("b"), P("c"), P("d") };
        var a = new List<Attribution>();
        foreach (var (dev, n) in new[] { ("a", 1), ("b", 2), ("c", 4), ("d", 10) })
            for (var i = 0; i < n; i++) a.Add(A(AttributionMethod.Rule, S(dev, 3)));
        Assert.Equal(3, Run(a, null, people).MedianBugs, 9);
    }

    [Fact]
    public void Coverage_CountsByFoundSprint()
    {
        Attribution Found() => new(++_bug, AttributionStatus.Attributed, AttributionMethod.Rule, null, null, null, false, 3, []);
        var a = new[]
        {
            Found(), Found(), St(AttributionStatus.NeedsReview, 3),
            St(AttributionStatus.NoDeveloperCause, 3), St(AttributionStatus.OutOfScope, 3),
        };
        Assert.Equal(new CoverageRow(3, 2, 1, 1, 1), Run(a).Coverage.Single(c => c.SprintId == 3));
    }

    [Fact]
    public void Range_NarrowsSprintsAndTotals()
    {
        var a = new[]
        {
            A(AttributionMethod.Rule, S(DevA, 2)), A(AttributionMethod.Rule, S(DevA, 3)),
            A(AttributionMethod.Rule, S(DevA, 5)),
        };
        var r = Run(a, Q(from: 3, to: 4));
        Assert.Equal([3, 4], r.Sprints.Select(s => s.SprintId));
        Assert.Equal(1, r.Comparison.Single(c => c.DeveloperKey == DevA).Bugs, 9);
        Assert.Equal([1, 0], Points(r, DevA));
    }

    private static MetricsResult RunOutOfOrderIds(int? from, int? to)
    {
        var nodes = new List<IterationNode>
        {
            new(30, @"Demo\A", "Sprint A", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31)),
            new(10, @"Demo\B", "Sprint B", new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30)),
            new(20, @"Demo\C", "Sprint C", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31)),
        };
        return MetricsCalculator.Compute([], SprintCalendar.Build(nodes, "Demo"), People(), Settings(), Q(from: from, to: to), Today);
    }

    [Fact]
    public void Range_FollowsSprintDates_NotIterationIds()
    {
        Assert.Equal([30, 10], RunOutOfOrderIds(30, 10).Sprints.Select(s => s.SprintId));
        Assert.Equal([10, 20], RunOutOfOrderIds(10, null).Sprints.Select(s => s.SprintId));
        Assert.Equal([30, 10], RunOutOfOrderIds(null, 10).Sprints.Select(s => s.SprintId));
    }

    [Fact]
    public void Range_IsEmpty_WhenFromIsAfterTo()
        => Assert.Empty(RunOutOfOrderIds(20, 30).Sprints);

    [Fact]
    public void Range_IsEmpty_WhenAnEndpointIsNotInTheCalendar()
    {
        Assert.Empty(RunOutOfOrderIds(99, 20).Sprints);
        Assert.Empty(RunOutOfOrderIds(30, 99).Sprints);
    }

    [Fact]
    public void EmptyInput_ReturnsEmptyResult()
    {
        var r = MetricsCalculator.Compute([], SprintCalendar.Build([], ""), [], Settings(), Q(), Today);
        Assert.Empty(r.Sprints);
        Assert.Empty(r.Series);
        Assert.Empty(r.TeamMedian);
        Assert.Empty(r.Comparison);
        Assert.Empty(r.Coverage);
        Assert.Equal(0, r.MedianBugs);
    }
}
