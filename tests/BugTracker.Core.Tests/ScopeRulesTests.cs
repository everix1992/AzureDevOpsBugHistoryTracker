using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using static BugTracker.Core.Tests.SnapshotBuilder;

namespace BugTracker.Core.Tests;

public class ScopeRulesTests
{
    private static Attribution Run(SnapshotBuilder builder)
    {
        var (s, settings) = builder.Build();
        return Assert.Single(AttributionEngine.Run(s, settings), a => a.BugId == 500);
    }

    private static void AssertOutOfScope(Attribution a, OutOfScopeReason reason)
    {
        Assert.Equal(AttributionStatus.OutOfScope, a.Status);
        Assert.Equal(reason, a.OutOfScopeReason);
        Assert.Empty(a.Shares);
    }

    private static void AssertInScope(Attribution a)
    {
        Assert.NotEqual(AttributionStatus.OutOfScope, a.Status);
        Assert.Null(a.OutOfScopeReason);
    }

    [Fact]
    public void Scope_CreatedBeforeStart_IsOut()
        => AssertOutOfScope(Run(new SnapshotBuilder().Bug(500, created: "2025-12-31", state: New)),
            OutOfScopeReason.BeforeStartDate);

    [Fact]
    public void Scope_CreatedOnStartDate_IsIn()
        => AssertInScope(Run(new SnapshotBuilder().Bug(500, created: "2026-01-01")));

    [Fact]
    public void Scope_CurrentlyOnHold_IsIn()
        => AssertInScope(Run(new SnapshotBuilder().Bug(500, state: Paused)));

    [Fact]
    public void Scope_NotADefectReason_IsOut()
        => AssertOutOfScope(Run(new SnapshotBuilder()
                .Bug(500, state: Closed, reason: "Duplicate")
                .Settings(x => x with { NotADefectReasons = ["duplicate"] })),
            OutOfScopeReason.NotADefect);

    [Fact]
    public void Scope_Gone_IsOut()
        => AssertOutOfScope(Run(new SnapshotBuilder().Bug(500, gone: true)), OutOfScopeReason.Gone);

    [Fact]
    public void Scope_IgnoredState_IsOut()
        => AssertOutOfScope(Run(new SnapshotBuilder().Bug(500, state: Discarded)), OutOfScopeReason.IgnoredState);

    [Fact]
    public void Scope_ExcludedGrandparent_IsOut()
        => AssertOutOfScope(Run(new SnapshotBuilder()
                .Feature(1).Feature(10, parent: 1)
                .Bug(500, parent: 10)
                .Settings(x => x with { ExcludedAncestorIds = [1] })),
            OutOfScopeReason.ExcludedAncestor);

    [Fact]
    public void Scope_ParentCycle_Terminates()
        // A non-empty exclusion list that matches nothing forces the walk round the whole cycle.
        => AssertInScope(Run(new SnapshotBuilder()
            .Feature(10, parent: 11).Feature(11, parent: 10)
            .Bug(500, parent: 10)
            .Settings(x => x with { ExcludedAncestorIds = [1] })));

    [Fact]
    public void Scope_ExcludedAreaWins()
        => AssertOutOfScope(Run(new SnapshotBuilder()
                .Bug(500, area: @"Demo\DBA")
                .Settings(x => x with { IncludedAreaPaths = ["Demo"], ExcludedAreaPaths = [@"Demo\DBA"] })),
            OutOfScopeReason.AreaFilter);

    [Fact]
    public void Scope_UnmappedState_StaysIn()
        => AssertInScope(Run(new SnapshotBuilder().Bug(500, state: "Brand New State")));

    [Theory]
    [InlineData(0, OutOfScopeReason.Gone)]
    [InlineData(1, OutOfScopeReason.IgnoredState)]
    [InlineData(2, OutOfScopeReason.NotADefect)]
    [InlineData(3, OutOfScopeReason.ExcludedAncestor)]
    [InlineData(4, OutOfScopeReason.AreaFilter)]
    [InlineData(5, OutOfScopeReason.BeforeStartDate)]
    public void Scope_ChecksRunInOrder(int checksPassed, OutOfScopeReason expected)
        => AssertOutOfScope(Run(new SnapshotBuilder()
                .Feature(1)
                .Bug(500, created: "2025-12-31",
                    gone: checksPassed < 1,
                    state: checksPassed < 2 ? Discarded : null,
                    reason: checksPassed < 3 ? "Duplicate" : null,
                    parent: checksPassed < 4 ? 1 : null,
                    area: checksPassed < 5 ? @"Demo\DBA" : "Demo")
                .Settings(x => x with
                {
                    NotADefectReasons = ["Duplicate"],
                    ExcludedAncestorIds = [1],
                    ExcludedAreaPaths = [@"Demo\DBA"],
                })),
            expected);
}
