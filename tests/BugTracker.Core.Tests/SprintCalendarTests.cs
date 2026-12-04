using BugTracker.Core.Model;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Tests;

public class SprintCalendarTests
{
    private static IterationNode N(int id, string path, string name, DateOnly? s, DateOnly? f) => new(id, path, name, s, f);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static List<IterationNode> Nodes() =>
    [
        N(1, @"Demo\Past", "Past", D(2018, 11, 1), D(2018, 11, 30)),
        N(2, @"Demo\Past\2026-01", "2026-01", D(2026, 1, 1), D(2026, 1, 31)),
        N(3, @"Demo\2026-02", "2026-02", D(2026, 2, 1), D(2026, 2, 28)),
        N(4, @"Demo\ProjectX", "ProjectX", null, null),
    ];

    [Fact]
    public void Build_TreatsDatedArchiveAsContainer()
    {
        var cal = SprintCalendar.Build(Nodes(), "Demo");
        Assert.Equal(["2026-01", "2026-02"], cal.Sprints.Select(s => s.Name));
    }

    [Fact]
    public void ForIteration_PrefersTheId()
    {
        var cal = SprintCalendar.Build(Nodes(), "Demo");
        Assert.Equal(3, cal.ForIteration(3, @"Demo\Past\2026-01")!.IterationId);
    }

    [Fact]
    public void ForIteration_MatchesThePathWhenThereIsNoId()
    {
        var cal = SprintCalendar.Build(Nodes(), "Demo");
        Assert.Equal(3, cal.ForIteration(null, @"demo\2026-02")!.IterationId);
    }

    [Fact]
    public void ForIteration_MatchesTheNameOfASprintMovedSince()
    {
        var cal = SprintCalendar.Build(Nodes(), "Demo");
        Assert.Equal(2, cal.ForIteration(null, @"Demo\2026-01")!.IterationId);
    }

    [Fact]
    public void ForIteration_SkipsANameTwoSprintsShare()
    {
        var nodes = Nodes();
        nodes.Add(N(7, @"Demo\Team B\2026-02", "2026-02", D(2026, 2, 1), D(2026, 2, 28)));
        var cal = SprintCalendar.Build(nodes, "Demo");
        Assert.Null(cal.ForIteration(null, @"Demo\Old\2026-02"));
        Assert.Equal(3, cal.ForIteration(null, @"Demo\2026-02")!.IterationId);
    }

    [Fact]
    public void ForIteration_IsNullForAnUndatedIteration()
    {
        var cal = SprintCalendar.Build(Nodes(), "Demo");
        Assert.Null(cal.ForIteration(null, @"Demo\ProjectX"));
        Assert.Null(cal.ForIteration(null, ""));
    }

    [Fact]
    public void Build_IgnoresNodesOutsideRoot()
    {
        var nodes = Nodes();
        nodes.Add(N(5, @"Other\2026-02", "2026-02", D(2026, 2, 1), D(2026, 2, 28)));
        Assert.Equal(2, SprintCalendar.Build(nodes, "Demo").Sprints.Count);
    }

    [Fact]
    public void Build_IgnoresNodeWithOnlyOneDate()
    {
        var nodes = Nodes();
        nodes.Add(N(6, @"Demo\Half", "Half", D(2026, 3, 1), null));
        Assert.Equal(2, SprintCalendar.Build(nodes, "Demo").Sprints.Count);
    }

    private static SprintCalendar Overlap() => SprintCalendar.Build(
    [
        N(10, @"Demo\A", "A", D(2026, 3, 1), D(2026, 3, 31)),
        N(11, @"Demo\B", "B", D(2026, 3, 15), D(2026, 4, 15)),
    ], "Demo");

    [Fact]
    public void Containing_PicksLatestStartOnOverlap()
        => Assert.Equal("B", Overlap().Containing(new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc))!.Name);

    [Fact]
    public void Containing_ReturnsNullOutsideAnySprint()
        => Assert.Null(Overlap().Containing(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void ById_ReturnsNullForNonSprintIteration()
    {
        var cal = SprintCalendar.Build(Nodes(), "Demo");
        Assert.Null(cal.ById(4));
        Assert.Null(cal.ById(null));
        Assert.NotNull(cal.ById(3));
    }
}
