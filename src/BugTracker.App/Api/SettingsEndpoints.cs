using BugTracker.Ado;
using BugTracker.App.Scanning;
using BugTracker.App.Security;
using BugTracker.App.Tray;
using BugTracker.Core.Settings;
using BugTracker.Data;

namespace BugTracker.App.Api;

public static class SettingsEndpoints
{
    private const int MinScanIntervalMinutes = 5;
    private const int MaxScanIntervalMinutes = 1440;
    private const int MinRequestsPerMinute = 10;
    private const int MaxRequestsPerMinute = 600;
    private const int MinPort = 1024;
    private const int MaxPort = 65535;

    public static void MapSettingsEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/api/settings", async (TrackerStore store, ICredentialStore credentials)
            => new SettingsDto(await store.GetSettingsAsync(), HasPat(credentials)));

        api.MapPut("/api/settings", SaveAsync);

        api.MapPost("/api/backfill/start", async (TrackerStore store, ICredentialStore credentials, Scanner scanner,
            ScanCoordinator coordinator, TimeProvider time, CancellationToken ct) =>
        {
            var state = await coordinator.RunExclusiveAsync<ScanState?>(async _ =>
            {
                var settings = await store.GetSettingsAsync();
                if (!ScanCoordinator.IsConfigured(settings, credentials)) return null;
                await scanner.ScheduleBackfillAsync(settings.TrackingStartDate, Today(time));
                return await store.GetScanStateAsync();
            }, ct);
            if (state is null) return Results.Conflict(new { error = "Not configured." });
            coordinator.Wake();
            return Results.Ok(StatusEndpoints.ToDto(state));
        });

        api.MapPost("/api/connection/test", TestConnectionAsync);

        api.MapPost("/api/ado/states", StatesAsync);

        api.MapGet("/api/settings/reasons", async (TrackerStore store) =>
        {
            var settings = await store.GetSettingsAsync();
            var bugTypes = settings.BugTypes.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var snapshot = await store.LoadSnapshotAsync(settings);
            return snapshot.Items.Values.Where(i => bugTypes.Contains(i.Type) && !string.IsNullOrEmpty(i.Reason))
                .Select(i => i.Reason!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        });
    }

    private static bool HasPat(ICredentialStore credentials) => !string.IsNullOrEmpty(credentials.ReadPat());

    private static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    private static string? Validate(TrackerSettings s)
    {
        if (!AdoUrl.IsAllowedProjectUrl(s.ProjectUrl))
            return "The project URL must be the project's own address, https://dev.azure.com/{organisation}/{project} or "
                + "https://{name}.visualstudio.com/{project}, with no team name after it.";
        if (s.ScanIntervalMinutes is < MinScanIntervalMinutes or > MaxScanIntervalMinutes)
            return $"The scan interval must be {MinScanIntervalMinutes} to {MaxScanIntervalMinutes} minutes.";
        if (s.MaxRequestsPerMinute is < MinRequestsPerMinute or > MaxRequestsPerMinute)
            return $"The request limit must be {MinRequestsPerMinute} to {MaxRequestsPerMinute} per minute.";
        if (s.Port is < MinPort or > MaxPort) return $"The port must be {MinPort} to {MaxPort}.";
        return null;
    }

    private static bool TypesChanged(TrackerSettings before, TrackerSettings after)
        => !before.BugTypes.SequenceEqual(after.BugTypes) || !before.StoryTypes.SequenceEqual(after.StoryTypes)
            || before.EstimateField != after.EstimateField;

    private static async Task<IResult> SaveAsync(SettingsRequest request, TrackerStore store, ICredentialStore credentials,
        Scanner scanner, ScanCoordinator coordinator, TimeProvider time, AppOptions options, ILogger<ScanCoordinator> log,
        CancellationToken ct)
    {
        if (request.Settings is not { } settings) return Results.BadRequest(new { error = "Settings are required." });
        if (Validate(settings) is { } problem) return Results.BadRequest(new { error = problem });
        settings = settings with { ProjectUrl = AdoUrl.Normalize(settings.ProjectUrl) };
        var reset = request.ResetData == true;
        var pat = string.IsNullOrWhiteSpace(request.Pat) ? null : request.Pat.Trim();

        var result = await coordinator.RunExclusiveAsync<(IResult? Refusal, bool BackfillSuggested)>(async c =>
        {
            var old = await store.GetSettingsAsync();
            var hadData = await store.HasWorkItemsAsync();
            var projectChanged = AdoUrl.ProjectKey(old.ProjectUrl) != AdoUrl.ProjectKey(settings.ProjectUrl);
            // A reset deletes the review log, which cannot be fetched again, so it is only done when it is needed.
            if (reset && !(projectChanged && hadData))
                return (Results.BadRequest(new
                {
                    error = "Stored data is only cleared when the project changes and data is stored.",
                }), false);
            if (projectChanged && hadData && !reset)
                return (Results.Conflict(new
                {
                    error = "Changing the project URL needs the stored data to be cleared.",
                    needsReset = true,
                }), false);

            var wasConfigured = ScanCoordinator.IsConfigured(old, credentials);
            if (reset) await store.ResetDataAsync();
            await store.SaveSettingsAsync(settings);
            if (pat is not null) credentials.WritePat(pat);

            var today = Today(time);
            if (reset || (!wasConfigured && ScanCoordinator.IsConfigured(settings, credentials)))
            {
                await store.SaveScanStateAsync(await store.GetScanStateAsync() with { Watermark = today });
                if (settings.TrackingStartDate < today) await scanner.ScheduleBackfillAsync(settings.TrackingStartDate, today);
            }
            else if (settings.TrackingStartDate < old.TrackingStartDate)
            {
                await scanner.ScheduleBackfillAsync(settings.TrackingStartDate, old.TrackingStartDate);
            }

            await scanner.RecomputeAsync(c);
            ApplyStartWithWindows(old, settings, options, log);
            return (null, hadData && !reset && TypesChanged(old, settings));
        }, ct);

        if (result.Refusal is not null) return result.Refusal;
        coordinator.TryRequestScan();
        return Results.Ok(new SavedSettingsDto(await store.GetSettingsAsync(), HasPat(credentials), result.BackfillSuggested));
    }

    private static void ApplyStartWithWindows(TrackerSettings old, TrackerSettings settings, AppOptions options,
        ILogger log)
    {
        if (old.StartWithWindows == settings.StartWithWindows || options.Demo || options.CredentialStore is not null)
            return;
        try
        {
            StartupRegistration.Apply(settings.StartWithWindows);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.LogWarning(e, "Could not update the start-with-Windows registration");
        }
    }

    private static async Task<IResult> TestConnectionAsync(ConnectionTestRequest request, TrackerStore store,
        ICredentialStore credentials, IAdoClientFactory factory, CancellationToken ct)
    {
        var url = request.ProjectUrl ?? "";
        if (!AdoUrl.IsAllowedProjectUrl(url))
            return Results.Ok(new ConnectionTestDto(false, ConnectionKind.BadUrl, "That is not an allowed project URL."));
        var pat = string.IsNullOrWhiteSpace(request.Pat) ? credentials.ReadPat() : request.Pat.Trim();
        if (string.IsNullOrEmpty(pat))
            return Results.Ok(new ConnectionTestDto(false, ConnectionKind.Auth, "No personal access token is available."));

        var rate = Math.Clamp((await store.GetSettingsAsync()).MaxRequestsPerMinute, MinRequestsPerMinute,
            MaxRequestsPerMinute);
        try
        {
            await factory.Create(url, pat, rate).GetIterationsAsync(ct);
            return Results.Ok(new ConnectionTestDto(true, ConnectionKind.Ok));
        }
        catch (AdoAuthenticationException)
        {
            return Results.Ok(new ConnectionTestDto(false, ConnectionKind.Auth, "Azure DevOps rejected the token."));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Results.Ok(new ConnectionTestDto(false, ConnectionKind.Other, Redact(e.Message, pat)));
        }
    }

    private static string Redact(string message, string pat)
    {
        var basic = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(":" + pat));
        return message.Replace(pat, "***", StringComparison.Ordinal).Replace(basic, "***", StringComparison.Ordinal);
    }

    // A POST, so a cross-site page cannot trigger it, and run through the scan gate, so its client never overlaps a
    // scan's paced requests.
    private static async Task<IResult> StatesAsync(TrackerStore store, ICredentialStore credentials,
        IAdoClientFactory factory, ScanCoordinator coordinator, CancellationToken ct)
        => await coordinator.RunExclusiveAsync(async c =>
        {
            var settings = await store.GetSettingsAsync();
            if (!AdoUrl.IsAllowedProjectUrl(settings.ProjectUrl) || !HasPat(credentials))
                return Results.Conflict(new { error = "A project URL and a token are needed first." });

            var snapshot = await store.LoadSnapshotAsync(settings);
            var result = new List<TypeStatesDto>();
            try
            {
                var client = factory.Create();
                foreach (var type in settings.BugTypes.Concat(settings.StoryTypes)
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var live = await client.GetStatesAsync(type, c);
                    var known = live.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var historical = new SortedSet<string>(StringComparer.Ordinal);
                    foreach (var item in snapshot.Items.Values.Where(i =>
                                 string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase)))
                    {
                        historical.Add(item.State);
                        historical.UnionWith(snapshot.RevisionsByItem[item.Id].Select(r => r.State));
                    }
                    result.Add(new TypeStatesDto(type, live.Select(s => new StateDto(s, false))
                        .Concat(historical.Where(s => !known.Contains(s)).Select(s => new StateDto(s, true))).ToList()));
                }
            }
            catch (AdoAuthenticationException)
            {
                return BadGateway("Azure DevOps rejected the token.");
            }
            catch (AdoRequestException)
            {
                return BadGateway("The request to Azure DevOps failed.");
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                return BadGateway("Azure DevOps could not be reached.");
            }
            return Results.Ok(result);
        }, ct);

    private static IResult BadGateway(string error)
        => Results.Json(new { error }, statusCode: StatusCodes.Status502BadGateway);
}
