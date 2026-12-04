using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Tests;

public class DevelopmentSprintResolverTests
{
    private const string Type = "Task";
    private const int S1 = 2, S2 = 3, Undated = 4;

    private static DateTime U(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    private static SprintCalendar Calendar() => SprintCalendar.Build(
    [
        new IterationNode(2, @"Demo\2026-01", "2026-01", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)),
        new IterationNode(3, @"Demo\2026-02", "2026-02", new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)),
        new IterationNode(4, @"Demo\ProjectX", "ProjectX", null, null),
    ], "Demo");

    private static Revision R(int rev, string state, DateTime at, int? iteration)
        => new(1, rev, at, state, "dev-a", iteration, "Demo", null);

    private static Revision R(int rev, string state, DateTime at, string iterationPath)
        => new(1, rev, at, state, "dev-a", null, iterationPath, null);

    private static WorkItem Item(int? iteration) => new() { Id = 1, Type = Type, IterationId = iteration };

    private static DevelopmentSprint Run(WorkItem item, params Revision[] revs)
        => DevelopmentSprintResolver.Resolve(item, revs, DeveloperResolverTests.States(), Calendar());

    [Fact]
    public void Sprint_UsesFirstExitDespiteLaterBounce()
    {
        var result = Run(Item(S2),
            R(1, "Coding", U(2026, 1, 5), S1),
            R(2, "Awaiting Test", U(2026, 1, 20), S1),
            R(3, "Coding", U(2026, 2, 3), S2),
            R(4, "Awaiting Test", U(2026, 2, 10), S2));
        Assert.Equal(S1, result.Sprint!.IterationId);
        Assert.Equal(U(2026, 1, 20), result.DevFinishedUtc);
    }

    [Fact]
    public void Sprint_OnHoldDuringDevelopmentEndsAtTheMoveOutOfHold()
    {
        var result = Run(Item(Undated),
            R(1, "Coding", U(2026, 1, 5), S1),
            R(2, "Paused", U(2026, 1, 20), S1),
            R(3, "Paused", U(2026, 2, 3), S2),
            R(4, "Awaiting Test", U(2026, 2, 10), S2),
            R(5, "Awaiting Test", U(2026, 2, 12), Undated));
        Assert.Equal(S2, result.Sprint!.IterationId);
        Assert.Equal(U(2026, 2, 10), result.DevFinishedUtc);
    }

    [Fact]
    public void Sprint_OnHoldDuringTestAddsNoSecondExit()
    {
        var result = Run(Item(S2),
            R(1, "Coding", U(2026, 1, 5), S1),
            R(2, "Awaiting Test", U(2026, 1, 20), S1),
            R(3, "Paused", U(2026, 2, 3), S2),
            R(4, "Awaiting Test", U(2026, 2, 10), S2));
        Assert.Equal(S1, result.Sprint!.IterationId);
        Assert.Equal(U(2026, 1, 20), result.DevFinishedUtc);
    }

    [Fact]
    public void Sprint_IgnoresSprintChangedInTheExitSave()
    {
        var result = Run(Item(S2),
            R(1, "Coding", U(2026, 1, 5), S1),
            R(2, "Awaiting Test", U(2026, 2, 2), S2));
        Assert.Equal(S1, result.Sprint!.IterationId);
    }

    [Fact]
    public void Sprint_FallsBackToDateWhenIterationIsUndated()
    {
        var result = Run(Item(Undated),
            R(1, "Coding", U(2026, 1, 5), Undated),
            R(2, "Awaiting Test", U(2026, 2, 10), Undated));
        Assert.Equal("2026-02", result.Sprint!.Name);
    }

    [Fact]
    public void Sprint_FallsBackToDateWhenIterationIdUnknown()
    {
        var result = Run(Item(9999),
            R(1, "Coding", U(2026, 1, 5), 9999),
            R(2, "Awaiting Test", U(2026, 2, 10), 9999));
        Assert.Equal("2026-02", result.Sprint!.Name);
    }

    [Fact]
    public void Sprint_MatchesThePathWhenRevisionsCarryNoIterationId()
    {
        var result = Run(Item(null),
            R(1, "Coding", U(2026, 1, 5), @"Demo\2026-01"),
            R(2, "Awaiting Test", U(2026, 2, 10), @"Demo\2026-01"));
        Assert.Equal(S1, result.Sprint!.IterationId);
    }

    [Fact]
    public void Sprint_MatchesTheCurrentPathWhenStillInDevelopmentWithNoIterationId()
    {
        var item = new WorkItem { Id = 1, Type = Type, IterationPath = @"Demo\2026-02" };
        var result = Run(item, R(1, "Coding", U(2026, 1, 5), @"Demo\2026-01"));
        Assert.Equal(S2, result.Sprint!.IterationId);
    }

    [Fact]
    public void Sprint_UsesCurrentIterationWhenStillInDevelopment()
    {
        var result = Run(Item(S2), R(1, "Coding", U(2026, 1, 5), S1));
        Assert.Equal(S2, result.Sprint!.IterationId);
        Assert.Null(result.DevFinishedUtc);
    }

    [Fact]
    public void Sprint_IsNullWhenNothingMatches()
    {
        var result = Run(Item(Undated), R(1, "New", U(2026, 1, 5), Undated));
        Assert.Null(result.Sprint);
        Assert.Null(result.DevFinishedUtc);
    }
}
