using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;

namespace BugTracker.Core.Tests;

public class DeveloperResolverTests
{
    private const string Type = "Task";
    private static readonly IReadOnlySet<string> Devs = new HashSet<string> { "dev-a", "dev-b" };

    internal static StateMap States() => new(new TrackerSettings
    {
        States = new()
        {
            [Type] = new()
            {
                ["New"] = StateCategory.New,
                ["Coding"] = StateCategory.InDevelopment,
                ["Retired Coding"] = StateCategory.InDevelopment,
                ["Awaiting Test"] = StateCategory.Resolved,
                ["Closed"] = StateCategory.Closed,
                ["Paused"] = StateCategory.OnHold,
            }
        }
    });

    private static Revision R(int rev, string state, string? who, DateTime? at = null)
        => new(1, rev, at ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(rev), state, who, null, "Demo", null);

    [Fact]
    public void Resolve_DropsPeopleNotOnDeveloperList()
    {
        var revs = new[] { R(1, "New", "ba-a"), R(2, "Coding", "dev-a"), R(3, "Coding", "qa-a"), R(4, "Awaiting Test", "qa-a") };
        Assert.Equal(["dev-a"], DeveloperResolver.Resolve(Type, revs, States(), Devs));
    }

    [Fact]
    public void Resolve_ReturnsBothDevelopersInOrder()
    {
        var revs = new[] { R(1, "Coding", "dev-b"), R(2, "Coding", "dev-a"), R(3, "Coding", "dev-b") };
        Assert.Equal(["dev-b", "dev-a"], DeveloperResolver.Resolve(Type, revs, States(), Devs));
    }

    [Fact]
    public void Resolve_CountsEveryInDevelopmentState()
    {
        Assert.Equal(["dev-a"], DeveloperResolver.Resolve(Type, [R(1, "Retired Coding", "dev-a")], States(), Devs));
    }

    [Fact]
    public void Resolve_IsEmptyWhenNeverInDevelopment()
    {
        Assert.Empty(DeveloperResolver.Resolve(Type, [R(1, "New", "dev-a"), R(2, "Closed", "dev-a")], States(), Devs));
    }

    [Fact]
    public void Resolve_IgnoresRevisionsAfterCutoff()
    {
        var revs = new[]
        {
            R(1, "Coding", "dev-a", new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc)),
            R(2, "Coding", "dev-b", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc)),
        };
        var cutoff = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(["dev-a"], DeveloperResolver.Resolve(Type, revs, States(), Devs, cutoff));
    }

    [Fact]
    public void Resolve_CountsRevisionExactlyAtCutoff()
    {
        var at = new DateTime(2026, 2, 1, 9, 30, 0, DateTimeKind.Utc);
        var revs = new[] { R(1, "Coding", "dev-a", at) };
        Assert.Equal(["dev-a"], DeveloperResolver.Resolve(Type, revs, States(), Devs, at));
        Assert.Empty(DeveloperResolver.Resolve(Type, revs, States(), Devs, at.AddSeconds(-1)));
    }

    [Fact]
    public void Resolve_CountsWhoeverHoldsItOnHoldDuringDevelopment()
    {
        var revs = new[]
        {
            R(1, "Coding", "dev-a"), R(2, "Paused", "dev-a"), R(3, "Paused", "dev-b"), R(4, "Awaiting Test", "qa-a"),
        };
        Assert.Equal(["dev-a", "dev-b"], DeveloperResolver.Resolve(Type, revs, States(), Devs));
    }

    [Fact]
    public void Resolve_SkipsOnHoldOutsideDevelopment()
    {
        var revs = new[]
        {
            R(1, "Paused", "dev-a"), R(2, "New", "dev-a"), R(3, "Paused", "dev-a"), R(4, "Coding", "dev-b"),
            R(5, "Awaiting Test", "qa-a"), R(6, "Paused", "dev-a"),
        };
        Assert.Equal(["dev-b"], DeveloperResolver.Resolve(Type, revs, States(), Devs));
    }

    [Fact]
    public void Resolve_IgnoresOnHoldRevisionsAfterCutoff()
    {
        var revs = new[]
        {
            R(1, "Coding", "dev-a", new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc)),
            R(2, "Paused", "dev-b", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc)),
        };
        var cutoff = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(["dev-a"], DeveloperResolver.Resolve(Type, revs, States(), Devs, cutoff));
    }
}
