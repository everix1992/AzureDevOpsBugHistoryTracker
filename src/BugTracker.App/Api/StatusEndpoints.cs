using BugTracker.App.Scanning;
using BugTracker.App.Security;
using BugTracker.Core.Settings;
using BugTracker.Data;

namespace BugTracker.App.Api;

public static class StatusEndpoints
{
    private const int ScanListLength = 50;

    public static void MapStatusEndpoints(this IEndpointRouteBuilder api, bool demo)
    {
        api.MapGet("/api/status", async (TrackerStore store, ICredentialStore credentials, ScanCoordinator coordinator) =>
        {
            var settings = await store.GetSettingsAsync();
            var state = await store.GetScanStateAsync();
            var lastScan = (await store.GetRecentScanRunsAsync(1)).FirstOrDefault();
            return new StatusDto(ScanCoordinator.IsConfigured(settings, credentials), credentials.ReadPat() is not null,
                coordinator.IsScanning, lastScan, ToDto(state), await UnmappedStatesAsync(store, settings), demo);
        });

        api.MapPost("/api/scan", async (ScanCoordinator coordinator, TrackerStore store, ICredentialStore credentials) =>
        {
            if (!ScanCoordinator.IsConfigured(await store.GetSettingsAsync(), credentials))
                return Results.Conflict(new { error = "Not configured." });
            return coordinator.TryRequestScan() ? Results.Accepted() : Results.Conflict(new { error = "A scan is running." });
        });

        api.MapGet("/api/scans", async (TrackerStore store) => await store.GetRecentScanRunsAsync(ScanListLength));

        api.MapPost("/api/backfill/cancel", (ScanCoordinator coordinator, TrackerStore store, CancellationToken ct)
            => SetCancelledAsync(coordinator, store, true, ct));
        api.MapPost("/api/backfill/resume", (ScanCoordinator coordinator, TrackerStore store, CancellationToken ct)
            => SetCancelledAsync(coordinator, store, false, ct));
    }

    internal static BackfillDto ToDto(ScanState state)
        => new(state.BackfillNextMonth is not null, state.BackfillNextMonth, state.BackfillUntil, state.BackfillCancelled);

    // The scan's own read-modify-write of the scan state would overwrite this flag, so it goes through the gate.
    private static async Task<IResult> SetCancelledAsync(ScanCoordinator coordinator, TrackerStore store, bool cancelled,
        CancellationToken ct)
    {
        var state = await coordinator.RunExclusiveAsync(async _ =>
        {
            var next = (await store.GetScanStateAsync()) with { BackfillCancelled = cancelled };
            await store.SaveScanStateAsync(next);
            return next;
        }, ct);
        if (!cancelled) coordinator.Wake();
        return Results.Ok(ToDto(state));
    }

    private static async Task<IReadOnlyList<UnmappedStateDto>> UnmappedStatesAsync(TrackerStore store,
        TrackerSettings settings)
    {
        var map = new StateMap(settings);
        var types = settings.BugTypes.Concat(settings.StoryTypes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var snapshot = await store.LoadSnapshotAsync(settings);
        var found = new HashSet<(string Type, string State)>();
        foreach (var item in snapshot.Items.Values.Where(i => types.Contains(i.Type)))
        {
            if (map.Categorize(item.Type, item.State) is null) found.Add((item.Type, item.State));
            foreach (var revision in snapshot.RevisionsByItem[item.Id])
                if (map.Categorize(item.Type, revision.State) is null) found.Add((item.Type, revision.State));
        }
        return found.OrderBy(f => f.Type, StringComparer.Ordinal).ThenBy(f => f.State, StringComparer.Ordinal)
            .Select(f => new UnmappedStateDto(f.Type, f.State)).ToList();
    }
}
