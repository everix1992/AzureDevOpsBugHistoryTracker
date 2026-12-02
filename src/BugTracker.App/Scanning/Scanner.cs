using System.Net;
using BugTracker.Ado;
using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;
using Microsoft.Extensions.Logging;

namespace BugTracker.App.Scanning;

/// <summary>Pulls work items from Azure DevOps into the store and re-runs attribution. Every Azure DevOps request is
/// awaited before the next is sent, and one scan uses one client so its pacing covers the whole scan.</summary>
public sealed class Scanner(TrackerStore store, IAdoClientFactory ado, TimeProvider time, ILogger<Scanner> log)
{
    private const int MaxAncestorLevels = 20;

    public async Task<ScanRun> RunRegularAsync(CancellationToken ct)
    {
        var started = time.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(started);
        return await RunAsync(ScanKind.Regular, started, async session =>
        {
            var state = await store.GetScanStateAsync();
            var since = state.Watermark?.AddDays(-1) ?? today;
            var reconcile = state.LastReconcile is not { } last || last < today;

            await RefreshIterationsAsync(session, ct);
            var stored = await store.LoadSnapshotAsync(session.Settings);
            var bugIds = await session.FindChangedSinceAsync(session.Settings.BugTypes, since, ct);
            var storyIds = (await session.FindChangedSinceAsync(session.Settings.StoryTypes, since, ct))
                .Where(stored.Items.ContainsKey);

            var requested = new SortedSet<int>(bugIds.Concat(storyIds));
            var causes = new HashSet<int>();
            if (reconcile)
            {
                var storedBugs = stored.Items.Values.Where(i => session.IsBugType(i.Type)).ToList();
                requested.UnionWith(storedBugs.Select(b => b.Id));
                requested.UnionWith(StoredAncestors(storedBugs, stored));
                causes = CauseItems(stored, session);
                requested.UnionWith(causes);
            }

            await FetchRequestedAsync(session, requested, bugIds.ToHashSet(), causes, stored, ct);
            await ExpandAndRecomputeAsync(session, ct);
            await store.SaveScanStateAsync(state with
            {
                Watermark = today,
                LastReconcile = reconcile ? today : state.LastReconcile,
            });
        }, ct);
    }

    /// <returns>Null when no backfill is pending.</returns>
    public async Task<ScanRun?> RunBackfillMonthAsync(CancellationToken ct)
    {
        var state = await store.GetScanStateAsync();
        if (state.BackfillNextMonth is not { } month) return null;

        return await RunAsync(ScanKind.Backfill, time.GetUtcNow().UtcDateTime, async session =>
        {
            var nextMonth = month.AddMonths(1);
            await RefreshIterationsAsync(session, ct);
            var stored = await store.LoadSnapshotAsync(session.Settings);
            var bugIds = await session.FindCreatedBetweenAsync(session.Settings.BugTypes, month, nextMonth, ct);

            await FetchRequestedAsync(session, new SortedSet<int>(bugIds), bugIds.ToHashSet(), new HashSet<int>(), stored,
                ct);
            await ExpandAndRecomputeAsync(session, ct);
            var done = state.BackfillUntil is not { } until || nextMonth > until;
            await store.SaveScanStateAsync(done
                ? state with { BackfillNextMonth = null, BackfillUntil = null }
                : state with { BackfillNextMonth = nextMonth });
        }, ct);
    }

    /// <summary>Stores the items that are not stored yet, with their links, and fetches the revisions of every given
    /// item whose stored history is behind.</summary>
    public async Task EnsureLoadedAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var session = new Session(ado.Create(), await store.GetSettingsAsync());
        var stored = await store.LoadSnapshotAsync(session.Settings);
        var items = ids.Distinct().Where(stored.Items.ContainsKey).ToDictionary(id => id, id => stored.Items[id]);
        foreach (var item in await FetchAndUpsertAsync(session, ids.Where(id => !items.ContainsKey(id)).ToHashSet(), ct))
            items[item.Id] = item;
        await FetchRevisionsWhenBehindAsync(session, items.Values, ct);
    }

    public async Task RecomputeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var settings = await store.GetSettingsAsync();
        var snapshot = await store.LoadSnapshotAsync(settings);
        await store.ReplaceAttributionsAsync(AttributionEngine.Run(snapshot, settings));
    }

    /// <summary>Starts a backfill from the first day of <paramref name="from"/>'s month, or widens the pending one so no
    /// waiting month is dropped. Clears <see cref="ScanState.BackfillCancelled"/>.</summary>
    public async Task ScheduleBackfillAsync(DateOnly from, DateOnly until)
    {
        var state = await store.GetScanStateAsync();
        var fromMonth = new DateOnly(from.Year, from.Month, 1);
        var merged = state.BackfillNextMonth is { } pending
            ? state with
            {
                BackfillNextMonth = pending < fromMonth ? pending : fromMonth,
                BackfillUntil = state.BackfillUntil is { } pendingUntil && pendingUntil > until ? pendingUntil : until,
            }
            : state with { BackfillNextMonth = fromMonth, BackfillUntil = until };
        await store.SaveScanStateAsync(merged with { BackfillCancelled = false });
    }

    /// <summary>Stores every child of the bug's parent that is not stored yet, whatever its type, and fetches the
    /// revisions of the story-type children whose stored history is behind. A bug with no parent has no siblings.</summary>
    public async Task LoadSiblingsAsync(int bugId, CancellationToken ct)
    {
        var session = new Session(ado.Create(), await store.GetSettingsAsync());
        await LoadSiblingsAsync(session, [bugId], await store.LoadSnapshotAsync(session.Settings), ct);
    }

    private async Task<ScanRun> RunAsync(ScanKind kind, DateTime started, Func<Session, Task> scan, CancellationToken ct)
    {
        Session? session = null;
        ScanResult result;
        string? error = null;
        Exception? failure = null;
        try
        {
            var settings = await store.GetSettingsAsync();
            session = new Session(ado.Create(), settings);
            await scan(session);
            result = ScanResult.Succeeded;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result = ScanResult.Cancelled;
        }
        catch (AdoAuthenticationException e)
        {
            result = ScanResult.AuthFailed;
            error = e.Message;
            failure = e;
        }
        catch (Exception e)
        {
            result = ScanResult.Failed;
            error = e.Message;
            failure = e;
        }

        var waits = session?.Client.ThrottleWaits ?? 0;
        var run = new ScanRun(0, kind, started, time.GetUtcNow().UtcDateTime, result, session?.ItemsFetched ?? 0,
            session?.RevisionsFetched ?? 0, error, waits > 0 ? $"throttled {waits} times" : null);
        if (result == ScanResult.Succeeded)
            log.LogInformation("{Kind} scan succeeded: {Items} items and {Revisions} revisions fetched.", kind,
                run.ItemsFetched, run.RevisionsFetched);
        else
            log.LogWarning(failure, "{Kind} scan ended as {Result}: {Error}", kind, result, error);
        return await store.AddScanRunAsync(run);
    }

    private async Task RefreshIterationsAsync(Session session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await store.ReplaceIterationsAsync(await session.Client.GetIterationsAsync(ct));
    }

    // A requested bug or cause that fails its check is marked gone rather than stored, so it keeps its stored type and
    // the engine still sees a gone bug or a gone story. An id that is both is judged as a bug. A new bug from another
    // project is stored, already gone. Any other item (an ancestor, a changed story) is stored when returned and left
    // alone when not.
    private async Task FetchRequestedAsync(Session session, IReadOnlyCollection<int> requested,
        IReadOnlySet<int> queriedBugIds, IReadOnlySet<int> reconciledCauses, Snapshot stored, CancellationToken ct)
    {
        if (requested.Count == 0) return;
        var fetched = (await session.FetchAsync(requested, ct)).ToDictionary(i => i.Id);

        var keep = new List<AdoWorkItem>();
        var gone = new List<int>();
        foreach (var id in requested)
        {
            stored.Items.TryGetValue(id, out var known);
            var isBug = queriedBugIds.Contains(id) || (known is not null && session.IsBugType(known.Type));
            var isCause = !isBug && reconciledCauses.Contains(id);
            if (!fetched.TryGetValue(id, out var item))
            {
                if (known is not null && (isBug || isCause)) gone.Add(id);
                continue;
            }

            var type = AdoMapper.ToWorkItem(item, session.Settings.EstimateField).Type;
            var valid = isBug ? session.IsBugType(type) && session.InProject(item)
                : !isCause || ((session.IsBugType(type) || session.IsStoryType(type)) && session.InProject(item));
            if (valid) keep.Add(item);
            else if (known is not null) gone.Add(id);
            else if (isBug && session.IsBugType(type)) keep.Add(item);
        }

        await UpsertAsync(session, keep);
        if (gone.Count > 0) await store.MarkGoneAsync(gone);
    }

    private async Task ExpandAndRecomputeAsync(Session session, CancellationToken ct)
    {
        await FetchMissingAncestorsAsync(session, await store.LoadSnapshotAsync(session.Settings), ct);

        var snapshot = await store.LoadSnapshotAsync(session.Settings);
        var missingTargets = InScopeBugs(snapshot, session)
            .SelectMany(bug => snapshot.LinksBySource[bug.Id])
            .Where(l => l.LinkType == LinkTypes.Related && !snapshot.Items.ContainsKey(l.TargetId))
            .Select(l => l.TargetId)
            .ToHashSet();
        await FetchAndUpsertAsync(session, missingTargets, ct);

        snapshot = await store.LoadSnapshotAsync(session.Settings);
        await FetchRevisionsWhenBehindAsync(session, CauseItems(snapshot, session).Select(id => snapshot.Items[id]), ct);

        snapshot = await store.LoadSnapshotAsync(session.Settings);
        var needReview = AttributionEngine.Run(snapshot, session.Settings)
            .Where(a => a.Status == AttributionStatus.NeedsReview)
            .Select(a => a.BugId)
            .ToList();
        await LoadSiblingsAsync(session, needReview, snapshot, ct);

        await RecomputeAsync(ct);
    }

    private async Task FetchMissingAncestorsAsync(Session session, Snapshot stored, CancellationToken ct)
    {
        var parentOf = stored.Items.Values.ToDictionary(i => i.Id, i => i.ParentId);
        var bugs = stored.Items.Values.Where(i => session.IsBugType(i.Type)).Select(i => i.Id).ToList();
        var requested = new HashSet<int>();
        for (var level = 0; level < MaxAncestorLevels; level++)
        {
            var missing = new SortedSet<int>();
            foreach (var bug in bugs)
            {
                var seen = new HashSet<int> { bug };
                var next = parentOf[bug];
                for (var hop = 0; hop < MaxAncestorLevels && next is { } id && seen.Add(id); hop++)
                {
                    if (!parentOf.TryGetValue(id, out var up))
                    {
                        if (requested.Add(id)) missing.Add(id);
                        break;
                    }
                    next = up;
                }
            }
            if (missing.Count == 0) return;
            foreach (var item in await FetchAndUpsertAsync(session, missing, ct))
                parentOf[item.Id] = item.ParentId;
        }
    }

    private async Task LoadSiblingsAsync(Session session, IReadOnlyCollection<int> bugIds, Snapshot stored,
        CancellationToken ct)
    {
        var childIds = new SortedSet<int>();
        foreach (var bugId in bugIds)
            if (stored.Items.TryGetValue(bugId, out var bug) && bug.ParentId is { } parent)
                childIds.UnionWith(stored.LinksBySource[parent]
                    .Where(l => l.LinkType == LinkTypes.Child)
                    .Select(l => l.TargetId));
        if (childIds.Count == 0) return;

        var children = childIds.Where(stored.Items.ContainsKey).ToDictionary(id => id, id => stored.Items[id]);
        foreach (var item in await FetchAndUpsertAsync(session, childIds.Where(id => !children.ContainsKey(id)).ToList(), ct))
            children[item.Id] = item;
        await FetchRevisionsWhenBehindAsync(session, children.Values.Where(c => session.IsStoryType(c.Type)), ct);
    }

    private async Task<IReadOnlyList<WorkItem>> FetchAndUpsertAsync(Session session, IReadOnlyCollection<int> ids,
        CancellationToken ct)
        => ids.Count == 0 ? [] : await UpsertAsync(session, await session.FetchAsync(ids, ct));

    private async Task<IReadOnlyList<WorkItem>> UpsertAsync(Session session, IReadOnlyCollection<AdoWorkItem> items)
    {
        if (items.Count == 0) return [];
        var mapped = items.Select(session.ToStoredItem).ToList();
        await store.UpsertWorkItemsAsync(mapped, items.SelectMany(AdoMapper.ToLinks).ToList());
        return mapped;
    }

    private async Task FetchRevisionsWhenBehindAsync(Session session, IEnumerable<WorkItem> items, CancellationToken ct)
    {
        var storedRevs = await store.GetStoredRevsAsync();
        foreach (var item in items.OrderBy(i => i.Id))
        {
            if (item.IsGone || storedRevs.GetValueOrDefault(item.Id) >= item.Rev) continue;
            IReadOnlyList<AdoRevision> revisions;
            try
            {
                revisions = await session.FetchRevisionsAsync(item.Id, ct);
            }
            catch (AdoRequestException e) when (e.Status == HttpStatusCode.NotFound)
            {
                // A deleted item answers 404. Left behind, it would be asked for, and fail, on every later scan.
                await store.MarkGoneAsync([item.Id]);
                continue;
            }
            // People go in before the history: once the history is stored the item is no longer behind, so a scan
            // that fails later would never come back for them.
            var people = new List<(string Key, string DisplayName)>();
            foreach (var revision in revisions)
                if (AdoMapper.ToPerson(revision) is { } person) people.Add(person);
            if (people.Count > 0) await store.UpsertPeopleAsync(people);
            await store.ReplaceRevisionsAsync(item.Id,
                revisions.Select(r => AdoMapper.ToRevision(r, session.Settings.EstimateField)).ToList());
        }
    }

    private static IEnumerable<WorkItem> InScopeBugs(Snapshot snapshot, Session session)
    {
        var states = new StateMap(session.Settings);
        return snapshot.Items.Values.Where(i =>
            session.IsBugType(i.Type) && ScopeRules.Evaluate(i, snapshot, session.Settings, states) is null);
    }

    /// <summary>Stored items that are a story- or bug-type <c>Related</c> target of an in-scope bug, or are chosen in an
    /// effective review decision.</summary>
    private static HashSet<int> CauseItems(Snapshot snapshot, Session session)
    {
        var causes = new HashSet<int>();
        foreach (var bug in InScopeBugs(snapshot, session))
            foreach (var link in snapshot.LinksBySource[bug.Id])
                if (link.LinkType == LinkTypes.Related && snapshot.Items.TryGetValue(link.TargetId, out var target)
                    && (session.IsStoryType(target.Type) || session.IsBugType(target.Type)))
                    causes.Add(target.Id);
        foreach (var choice in snapshot.Reviews.Values.SelectMany(r => r.Choices))
            if (snapshot.Items.ContainsKey(choice.ItemId))
                causes.Add(choice.ItemId);
        return causes;
    }

    private static IEnumerable<int> StoredAncestors(IEnumerable<WorkItem> bugs, Snapshot stored)
    {
        var ancestors = new HashSet<int>();
        foreach (var bug in bugs)
        {
            var seen = new HashSet<int> { bug.Id };
            var next = bug.ParentId;
            for (var hop = 0; hop < MaxAncestorLevels && next is { } id && seen.Add(id)
                              && stored.Items.TryGetValue(id, out var parent); hop++)
            {
                ancestors.Add(id);
                next = parent.ParentId;
            }
        }
        return ancestors;
    }

    /// <summary>One client and its request counts, shared by every request of one scan or one on-demand load.</summary>
    private sealed class Session(IAdoClient client, TrackerSettings settings)
    {
        private readonly HashSet<string> _bugTypes = new(settings.BugTypes, StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _storyTypes = new(settings.StoryTypes, StringComparer.OrdinalIgnoreCase);
        private readonly Lazy<string> _project = new(() => AdoUrl.ProjectName(settings.ProjectUrl));

        public IAdoClient Client { get; } = client;
        public TrackerSettings Settings { get; } = settings;

        /// <summary>Work items returned by the client.</summary>
        public int ItemsFetched { get; private set; }

        /// <summary>Revision records returned by the client.</summary>
        public int RevisionsFetched { get; private set; }

        public bool IsBugType(string type) => _bugTypes.Contains(type);
        public bool IsStoryType(string type) => _storyTypes.Contains(type);

        // An item that does not report its project is taken to be in this one.
        public bool InProject(AdoWorkItem item)
            => AdoMapper.ProjectOf(item) is not { } project
               || project.Equals(_project.Value, StringComparison.OrdinalIgnoreCase);

        /// <summary>The item as it is stored. A bug or story from another project is stored already gone: the app
        /// tracks one project, so it can never be a cause, and being stored keeps it from being requested again.
        /// </summary>
        public WorkItem ToStoredItem(AdoWorkItem item)
        {
            var mapped = AdoMapper.ToWorkItem(item, Settings.EstimateField);
            mapped.IsGone = (IsBugType(mapped.Type) || IsStoryType(mapped.Type)) && !InProject(item);
            return mapped;
        }

        public async Task<IReadOnlyList<int>> FindChangedSinceAsync(string[] types, DateOnly since, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return await Client.FindChangedSinceAsync(types, since, ct);
        }

        public async Task<IReadOnlyList<int>> FindCreatedBetweenAsync(string[] types, DateOnly from, DateOnly to,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return await Client.FindCreatedBetweenAsync(types, from, to, ct);
        }

        public async Task<IReadOnlyList<AdoWorkItem>> FetchAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var items = await Client.GetWorkItemsAsync(ids, ct);
            ItemsFetched += items.Count;
            return items;
        }

        public async Task<IReadOnlyList<AdoRevision>> FetchRevisionsAsync(int id, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var revisions = await Client.GetRevisionsAsync(id, ct);
            RevisionsFetched += revisions.Count;
            return revisions;
        }
    }
}
