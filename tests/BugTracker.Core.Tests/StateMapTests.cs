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
}
