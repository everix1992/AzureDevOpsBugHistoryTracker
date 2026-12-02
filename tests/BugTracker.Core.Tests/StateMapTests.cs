using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Tests;

public class StateMapTests
{
    private static StateMap Map() => new(new TrackerSettings
    {
        States = new()
        {
            ["Bug"] = new() { ["Coding"] = StateCategory.InDevelopment },
        },
    });

    [Fact]
    public void Categorize_IsCaseInsensitive()
        => Assert.Equal(StateCategory.InDevelopment, Map().Categorize("bug", "CODING"));

    [Fact]
    public void Categorize_ReturnsNullForUnmappedState()
        => Assert.Null(Map().Categorize("Bug", "Brand New State"));

    private static StateMap HistoryMap() => new(new TrackerSettings
    {
        States = new()
        {
            ["Bug"] = new()
            {
                ["New"] = StateCategory.New,
                ["Coding"] = StateCategory.InDevelopment,
                ["Awaiting Test"] = StateCategory.Resolved,
                ["Paused"] = StateCategory.OnHold,
            },
        },
    });

    private static Revision R(int rev, string state)
        => new(1, rev, new DateTime(2026, 1, rev, 0, 0, 0, DateTimeKind.Utc), state, null, null, "Demo", null);

    [Fact]
    public void CategorizeHistory_OnHoldTakesTheLastCategoryBeforeIt()
    {
        var revs = new[]
        {
            R(1, "New"), R(2, "Coding"), R(3, "Paused"), R(4, "Paused"), R(5, "Coding"), R(6, "Awaiting Test"),
            R(7, "Paused"),
        };
        Assert.Equal(
            new StateCategory?[]
            {
                StateCategory.New, StateCategory.InDevelopment, StateCategory.InDevelopment,
                StateCategory.InDevelopment, StateCategory.InDevelopment, StateCategory.Resolved, StateCategory.Resolved,
            },
            HistoryMap().CategorizeHistory("Bug", revs));
    }

    [Fact]
    public void CategorizeHistory_OnHoldWithNoMappedStateBeforeItHasNoCategory()
    {
        var revs = new[] { R(1, "Paused"), R(2, "Brand New State"), R(3, "Paused"), R(4, "Coding") };
        Assert.Equal(new StateCategory?[] { null, null, null, StateCategory.InDevelopment },
            HistoryMap().CategorizeHistory("Bug", revs));
    }
}
