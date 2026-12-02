using BugTracker.App.Scanning;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;

namespace BugTracker.App.Api;

public static class PeopleEndpoints
{
    public static void MapPeopleEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/api/people", async (TrackerStore store) => await ListAsync(store));

        api.MapPut("/api/people/{key}", async (string key, PersonUpdateRequest body, TrackerStore store,
            Scanner scanner, ScanCoordinator coordinator, CancellationToken ct) =>
        {
            var found = await coordinator.RunExclusiveAsync(async c =>
            {
                if ((await store.GetPeopleAsync()).All(p => p.Key != key)) return false;
                await store.SetPersonFlagsAsync(key, body.IsDeveloper, body.IsActive, body.IsMe);
                await scanner.RecomputeAsync(c);
                return true;
            }, ct);
            return found
                ? Results.Ok((await ListAsync(store)).Single(p => p.Key == key))
                : Results.NotFound(new { error = "Unknown person." });
        });
    }

    private static async Task<IReadOnlyList<PersonDto>> ListAsync(TrackerStore store)
    {
        var settings = await store.GetSettingsAsync();
        var map = new StateMap(settings);
        var snapshot = await store.LoadSnapshotAsync(settings);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in snapshot.Items.Values)
        {
            var revisions = snapshot.RevisionsByItem[item.Id].OrderBy(r => r.Rev).ToList();
            var categories = map.CategorizeHistory(item.Type, revisions);
            for (var i = 0; i < revisions.Count; i++)
                if (revisions[i].AssignedToKey is { } key && categories[i] == StateCategory.InDevelopment)
                    seen.Add(key);
        }

        return (await store.GetPeopleAsync())
            .Select(p => new PersonDto(p.Key, p.DisplayName, p.IsDeveloper, p.IsActive, p.IsMe, seen.Contains(p.Key)))
            .OrderByDescending(p => p.SeenInDevelopment)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .ToList();
    }
}
