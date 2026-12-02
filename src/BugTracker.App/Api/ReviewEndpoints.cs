using System.Text.Json;
using BugTracker.App.Scanning;
using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;

namespace BugTracker.App.Api;

public static class ReviewEndpoints
{
    private const int DefaultPage = 50, MaxPage = 200, DefaultSample = 10, MaxSample = 50;
    private const string BlindStatus = "SpotCheck";

    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    public static void MapReviewEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/api/review", ListAsync);
        api.MapGet("/api/review/spotcheck/stats", StatsAsync);
        api.MapGet("/api/review/export", ExportAsync);
        api.MapGet("/api/review/{bugId:int}", DetailAsync);
        api.MapPost("/api/review/spotcheck", SampleAsync);
        api.MapPost("/api/review/{bugId:int}/siblings", SiblingsAsync);
        api.MapPost("/api/review/{bugId:int}/lookup", LookupAsync);
        api.MapPut("/api/review/{bugId:int}", PutAsync);
    }

    /// <summary>Everything one request reads, loaded once from the store.</summary>
    private sealed class View(TrackerSettings settings, Snapshot snapshot,
        IReadOnlyDictionary<int, Attribution> attributions, IReadOnlyDictionary<string, string> names)
    {
        public TrackerSettings Settings { get; } = settings;
        public Snapshot Snapshot { get; } = snapshot;
        public IReadOnlyDictionary<int, Attribution> Attributions { get; } = attributions;

        public static async Task<View> LoadAsync(TrackerStore store)
        {
            var settings = await store.GetSettingsAsync();
            var snapshot = await store.LoadSnapshotAsync(settings);
            var attributions = (await store.GetAttributionsAsync()).ToDictionary(a => a.BugId);
            var names = (await store.GetPeopleAsync()).ToDictionary(p => p.Key, p => p.DisplayName);
            return new View(settings, snapshot, attributions, names);
        }

        public bool IsBug(int id)
            => Snapshot.Items.TryGetValue(id, out var item) && Attributions.ContainsKey(id)
               && Settings.BugTypes.Contains(item.Type, StringComparer.OrdinalIgnoreCase);

        public string? SprintName(int? iterationId) => Snapshot.Calendar.ById(iterationId)?.Name;

        public ReviewRow Row(int bugId, bool blind)
        {
            var bug = Snapshot.Items[bugId];
            var a = Attributions[bugId];
            var parent = bug.ParentId is { } p ? Snapshot.Items.GetValueOrDefault(p) : null;
            var url = $"{Settings.ProjectUrl.TrimEnd('/')}/_workitems/edit/{bugId}";
            if (blind)
                return new ReviewRow(bugId, bug.Title, bug.State, bug.CreatedUtc, bug.ParentId, parent?.Title,
                    BlindStatus, null, null, null, false, SprintName(a.FoundSprintIterationId), [], url);
            var shares = a.Shares.Select(s => new ShareDto(s.CauseItemId,
                Snapshot.Items.GetValueOrDefault(s.CauseItemId)?.Title ?? "", s.DeveloperKey, names.GetValueOrDefault(s.DeveloperKey, s.DeveloperKey),
                SprintName(s.SprintIterationId), s.Weight)).ToList();
            return new ReviewRow(bugId, bug.Title, bug.State, bug.CreatedUtc, bug.ParentId, parent?.Title,
                a.Status.ToString(), a.ReviewReason?.ToString() ?? a.OutOfScopeReason?.ToString(),
                a.Method?.ToString(), a.Rule, a.Deferred, SprintName(a.FoundSprintIterationId), shares, url);
        }

        public CandidateDto Candidate(CandidateFact fact)
            => new(fact,
                fact.DeveloperKeys.Select(k => names.GetValueOrDefault(k, k)).ToList(),
                SprintName(fact.SprintIterationId));

        public IReadOnlyList<CandidateFact> Candidates(int bugId)
            => ReviewCandidates.For(Snapshot.Items[bugId], Snapshot, Settings);

        public ReviewDetailDto Detail(int bugId)
        {
            var decision = Snapshot.Reviews.GetValueOrDefault(bugId);
            return new ReviewDetailDto(Row(bugId, false), Candidates(bugId).Select(f => Candidate(f)).ToList(),
                decision is null
                    ? null
                    : new ReviewDecisionDto(decision.Outcome.ToString(), decision.Choices, decision.DecidedUtc));
        }

        public BlindReviewDetailDto BlindDetail(int bugId)
        {
            var states = new StateMap(Settings);
            DateTime? Finished(CandidateFact f)
            {
                var item = Snapshot.Items[f.ItemId];
                return DevelopmentSprintResolver.Resolve(item, Snapshot.RevisionsByItem[item.Id], states, Snapshot.Calendar)
                    .DevFinishedUtc;
            }

            // Source and the same-parent / created-before facts are left out: they would show which candidates are
            // Related links, and so which one a rule picked.
            var candidates = Candidates(bugId)
                .Select(f => (Fact: f, Finished: Finished(f)))
                .OrderBy(x => x.Finished is null)
                .ThenByDescending(x => x.Finished)
                .ThenBy(x => x.Fact.ItemId)
                .Select(x => new BlindCandidateDto(x.Fact.ItemId, x.Fact.Type, x.Fact.Title, x.Fact.State,
                    x.Fact.DeveloperKeys, x.Fact.DeveloperKeys.Select(k => names.GetValueOrDefault(k, k)).ToList(),
                    SprintName(x.Fact.SprintIterationId), x.Fact.DaysFromDevFinishToBug))
                .ToList();
            return new BlindReviewDetailDto(Row(bugId, true), candidates, null);
        }
    }

    private static async Task<IResult> ListAsync(TrackerStore store, string? status, string? reason, int? foundSprintId,
        bool? mine, int? skip, int? take)
    {
        var wanted = AttributionStatus.NeedsReview;
        if (!string.IsNullOrEmpty(status) && !Enum.TryParse(status, true, out wanted))
            return Results.BadRequest(new { error = "Unknown status." });

        var view = await View.LoadAsync(store);
        var me = (await store.GetPeopleAsync()).FirstOrDefault(p => p.IsMe)?.Key;
        var rows = view.Attributions.Values
            .Where(a => view.IsBug(a.BugId) && a.Status == wanted)
            .Where(a => string.IsNullOrEmpty(reason)
                        || string.Equals(a.ReviewReason?.ToString() ?? a.OutOfScopeReason?.ToString(), reason,
                            StringComparison.OrdinalIgnoreCase))
            .Where(a => foundSprintId is null || a.FoundSprintIterationId == foundSprintId)
            .Where(a => mine != true
                        || (me is not null && view.Candidates(a.BugId).Any(c => c.DeveloperKeys.Contains(me))))
            .OrderByDescending(a => view.Snapshot.Items[a.BugId].CreatedUtc)
            .ThenByDescending(a => a.BugId)
            .ToList();
        var page = rows.Skip(Math.Max(0, skip ?? 0)).Take(Math.Clamp(take ?? DefaultPage, 1, MaxPage))
            .Select(a => view.Row(a.BugId, false)).ToList();
        return Results.Ok(new ReviewListDto(rows.Count, page));
    }

    private static async Task<IResult> DetailAsync(int bugId, bool? blind, TrackerStore store)
    {
        var view = await View.LoadAsync(store);
        if (!view.IsBug(bugId)) return NotFound("Unknown bug.");
        if (blind != true) return Results.Ok(view.Detail(bugId));
        return await store.GetSpotCheckSampleAsync(bugId) is null
            ? NotFound("This bug is not in a spot-check sample.")
            : Results.Ok(view.BlindDetail(bugId));
    }

    private static async Task<IResult> SiblingsAsync(int bugId, TrackerStore store, Scanner scanner,
        ScanCoordinator coordinator, CancellationToken ct)
    {
        var detail = await coordinator.RunExclusiveAsync<ReviewDetailDto?>(async c =>
        {
            if (!(await View.LoadAsync(store)).IsBug(bugId)) return null;
            await scanner.LoadSiblingsAsync(bugId, c);
            return (await View.LoadAsync(store)).Detail(bugId);
        }, ct);
        return detail is null ? NotFound("Unknown bug.") : Results.Ok(detail);
    }

    private static async Task<IResult> LookupAsync(int bugId, LookupRequest body, TrackerStore store, Scanner scanner,
        ScanCoordinator coordinator, CancellationToken ct)
    {
        var candidate = await coordinator.RunExclusiveAsync<CandidateDto?>(async c =>
        {
            if (!(await View.LoadAsync(store)).IsBug(bugId)) return null;
            await scanner.EnsureLoadedAsync([body.WorkItemId], c);
            var view = await View.LoadAsync(store);
            if (!view.Snapshot.Items.TryGetValue(body.WorkItemId, out var item) || item.IsGone) return null;
            return view.Candidate(ReviewCandidates.Describe(view.Snapshot.Items[bugId], item, ReviewCandidates.Lookup,
                view.Snapshot, view.Settings));
        }, ct);
        return candidate is null ? NotFound("Azure DevOps has no such work item.") : Results.Ok(candidate);
    }

    private static async Task<IResult> PutAsync(int bugId, ReviewRequest body, TrackerStore store, Scanner scanner,
        ScanCoordinator coordinator, TimeProvider time, CancellationToken ct)
        => await coordinator.RunExclusiveAsync(async c =>
        {
            var view = await View.LoadAsync(store);
            if (!view.IsBug(bugId)) return NotFound("Unknown bug.");
            var spot = body.SpotCheck == true;
            if (spot && body.Outcome == ReviewOutcome.Defer)
                return Results.BadRequest(new { error = "A spot-check cannot be deferred." });

            var choices = body.Outcome == ReviewOutcome.Attribute ? (body.Choices ?? []).ToList() : [];
            if (Validate(view, bugId, body.Outcome, choices) is { } invalid)
                return Results.BadRequest(new { error = invalid });

            var shown = (body.ShownItemIds ?? []).Distinct().ToList();
            if (shown.Any(id => !view.Snapshot.Items.ContainsKey(id)))
                return Results.BadRequest(new { error = "A shown item is not stored." });

            SpotCheckSample? sample = null;
            if (spot)
            {
                sample = await store.GetSpotCheckSampleAsync(bugId);
                if (sample is null)
                    return Results.Conflict(new { error = "This bug is not in a spot-check sample." });
                if (!StillAttributedTo(view.Attributions[bugId], sample))
                {
                    await store.DeleteSpotCheckSampleAsync(bugId);
                    return Results.Conflict(new
                        { error = "The automatic attribution has changed since the sample was drawn." });
                }
            }

            var bug = view.Snapshot.Items[bugId];
            var known = view.Candidates(bugId).ToDictionary(f => f.ItemId);
            var facts = shown.Concat(choices.Select(ch => ch.ItemId)).Distinct()
                .Select(id => known.TryGetValue(id, out var fact)
                    ? fact
                    : ReviewCandidates.Describe(bug, view.Snapshot.Items[id], ReviewCandidates.Lookup, view.Snapshot,
                        view.Settings))
                .ToList();
            await store.SaveReviewAsync(new ReviewDecision(bugId, body.Outcome, choices,
                time.GetUtcNow().UtcDateTime, JsonSerializer.Serialize(facts, SnapshotJson), sample?.Rule,
                sample?.PickItemId));
            // Before the recompute: if it fails, the decision is already logged, and a retry must not log it again.
            if (sample is not null) await store.DeleteSpotCheckSampleAsync(bugId);
            await scanner.RecomputeAsync(c);
            return Results.Ok((await View.LoadAsync(store)).Row(bugId, false));
        }, ct);

    private static string? Validate(View view, int bugId, ReviewOutcome outcome, List<ReviewChoice> choices)
    {
        if (outcome != ReviewOutcome.Attribute) return null;
        if (choices.Count == 0) return "Attribute needs at least one choice.";
        if (choices.Select(ch => ch.ItemId).Distinct().Count() != choices.Count) return "An item may be chosen once.";
        var bug = view.Snapshot.Items[bugId];
        var states = new StateMap(view.Settings);
        foreach (var choice in choices)
        {
            if (!view.Snapshot.Items.TryGetValue(choice.ItemId, out var item) || item.IsGone)
                return $"Item {choice.ItemId} is missing or gone.";
            if (choice.DeveloperKey is { } key)
            {
                if (!view.Snapshot.DeveloperKeys.Contains(key)) return $"'{key}' is not a developer.";
            }
            else if (DeveloperResolver.Resolve(item.Type, view.Snapshot.RevisionsByItem[item.Id], states,
                         view.Snapshot.DeveloperKeys, bug.CreatedUtc).Count == 0)
            {
                return $"Item {choice.ItemId} has no developer; choose one.";
            }
        }
        return null;
    }

    private static bool StillAttributedTo(Attribution a, SpotCheckSample sample)
        => a is { Status: AttributionStatus.Attributed, Method: AttributionMethod.Rule }
           && a.Rule == sample.Rule && a.Shares.Count > 0 && a.Shares.All(s => s.CauseItemId == sample.PickItemId);

    private static async Task<IResult> SampleAsync(TrackerStore store, Scanner scanner, ScanCoordinator coordinator,
        Random random, TimeProvider time, int? take, CancellationToken ct)
    {
        var count = Math.Clamp(take ?? DefaultSample, 1, MaxSample);
        var rows = await coordinator.RunExclusiveAsync(async c =>
        {
            var view = await View.LoadAsync(store);
            var eligible = view.Attributions.Values
                .Where(a => view.IsBug(a.BugId)
                            && a is { Status: AttributionStatus.Attributed, Method: AttributionMethod.Rule, Rule: not null }
                            && a.Shares.Count > 0 && !view.Snapshot.Reviews.ContainsKey(a.BugId))
                .OrderBy(a => a.BugId)
                .ToList();
            var n = Math.Min(count, eligible.Count);
            for (var i = 0; i < n; i++)
            {
                var j = random.Next(i, eligible.Count);
                (eligible[i], eligible[j]) = (eligible[j], eligible[i]);
            }

            var picked = eligible.Take(n).ToList();
            foreach (var a in picked) await scanner.LoadSiblingsAsync(a.BugId, c);
            var now = time.GetUtcNow().UtcDateTime;
            await store.SaveSpotCheckSamplesAsync(picked
                .Select(a => new SpotCheckSample(a.BugId, a.Rule!, a.Shares[0].CauseItemId, now)).ToList());
            var fresh = await View.LoadAsync(store);
            return picked.Select(a => fresh.Row(a.BugId, true)).ToList();
        }, ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> StatsAsync(TrackerStore store)
        => Results.Ok((await store.GetReviewLogAsync())
            .Where(d => d.SpotCheckRule is not null)
            .GroupBy(d => d.SpotCheckRule!)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new SpotCheckStatDto(g.Key, g.Count(), g.Count(d => d.Outcome == ReviewOutcome.Attribute
                && d.Choices.Count == 1 && d.Choices[0].ItemId == d.SpotCheckPickItemId)))
            .ToList());

    private static async Task<IResult> ExportAsync(TrackerStore store)
        => Results.Ok((await store.GetReviewLogAsync())
            .Select(d => new ReviewExportEntry(d.BugId, d.DecidedUtc, d.Outcome, d.Choices,
                JsonSerializer.Deserialize<List<CandidateFact>>(d.CandidateSnapshotJson, SnapshotJson) ?? [],
                d.SpotCheckRule, d.SpotCheckPickItemId))
            .ToList());

    private static IResult NotFound(string error) => Results.NotFound(new { error });
}
