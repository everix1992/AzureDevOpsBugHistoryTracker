using System.Globalization;
using BugTracker.Core.Metrics;
using BugTracker.Data;

namespace BugTracker.App.Api;

public static class MetricsEndpoints
{
    public static void MapMetricsEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/api/metrics", MetricsAsync);
        api.MapGet("/api/sprints", SprintsAsync);
    }

    private static async Task<IResult> MetricsAsync(HttpRequest request, TrackerStore store, TimeProvider time)
    {
        var query = request.Query;
        if (!TryInt(query["fromSprintId"], out var from)) return Bad("fromSprintId must be a whole number.");
        if (!TryInt(query["toSprintId"], out var to)) return Bad("toSprintId must be a whole number.");
        if (!TryInt(query["followUpDays"], out var followUp)) return Bad("followUpDays must be a whole number.");
        if (followUp < 0) return Bad("followUpDays cannot be negative.");

        var filter = MethodFilter.All;
        if (!string.IsNullOrEmpty(query["filter"]) && !Enum.TryParse(query["filter"], true, out filter))
            return Bad("Unknown filter.");

        var includeInactive = false;
        if (!string.IsNullOrEmpty(query["includeInactive"]) && !bool.TryParse(query["includeInactive"], out includeInactive))
            return Bad("includeInactive must be true or false.");

        var developers = query["developers"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var settings = await store.GetSettingsAsync();
        var calendar = await store.GetCalendarAsync(settings);
        var attributions = await store.GetAttributionsAsync();
        var people = await store.GetPeopleAsync();
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

        return Results.Ok(MetricsCalculator.Compute(attributions, calendar, people, settings,
            new MetricsQuery(from, to, developers.Length == 0 ? null : developers, filter, includeInactive, followUp),
            today));
    }

    private static async Task<IResult> SprintsAsync(TrackerStore store)
        => Results.Ok((await store.GetCalendarAsync(await store.GetSettingsAsync())).Sprints);

    private static IResult Bad(string error) => Results.BadRequest(new { error });

    private static bool TryInt(string? raw, out int? value)
    {
        value = null;
        if (string.IsNullOrEmpty(raw)) return true;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return false;
        value = parsed;
        return true;
    }
}
