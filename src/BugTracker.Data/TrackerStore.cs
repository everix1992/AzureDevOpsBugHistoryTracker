using System.Text.Json;
using System.Text.Json.Serialization;
using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Core.Sprints;
using Microsoft.EntityFrameworkCore;

namespace BugTracker.Data;

public sealed class TrackerStore(IDbContextFactory<TrackerDbContext> factory)
{
    private const string SettingsKey = "settings";
    private const string ScanStateKey = "scanstate";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public async Task MigrateAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }

    private static async Task<T?> ReadKeyAsync<T>(TrackerDbContext db, string key)
    {
        var row = await db.KeyValues.AsNoTracking().FirstOrDefaultAsync(k => k.Key == key);
        return row is null ? default : JsonSerializer.Deserialize<T>(row.Json, Json);
    }

    private static async Task WriteKeyAsync<T>(TrackerDbContext db, string key, T value)
    {
        var json = JsonSerializer.Serialize(value, Json);
        var row = await db.KeyValues.FindAsync(key);
        if (row is null) db.KeyValues.Add(new KeyValueRow { Key = key, Json = json });
        else row.Json = json;
        await db.SaveChangesAsync();
    }

    public async Task<TrackerSettings> GetSettingsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await ReadKeyAsync<TrackerSettings>(db, SettingsKey) ?? new TrackerSettings();
    }

    public async Task SaveSettingsAsync(TrackerSettings settings)
    {
        await using var db = await factory.CreateDbContextAsync();
        await WriteKeyAsync(db, SettingsKey, settings);
    }

    public async Task UpsertWorkItemsAsync(IReadOnlyCollection<WorkItem> items, IReadOnlyCollection<WorkItemLink> links)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var ids = items.Select(i => i.Id).ToList();
        var existing = await db.WorkItems.Where(w => ids.Contains(w.Id)).ToDictionaryAsync(w => w.Id);
        var accepted = new HashSet<int>();
        foreach (var item in items)
        {
            if (existing.TryGetValue(item.Id, out var stored))
            {
                if (item.Rev < stored.Rev) continue;
                db.Entry(stored).CurrentValues.SetValues(item);
            }
            else
            {
                var copy = Copy(item);
                db.WorkItems.Add(copy);
                existing[item.Id] = copy;
            }
            accepted.Add(item.Id);
        }

        var old = await db.Links.Where(l => accepted.Contains(l.SourceId)).ToListAsync();
        db.Links.RemoveRange(old);
        await db.SaveChangesAsync();
        foreach (var l in links.Where(l => accepted.Contains(l.SourceId)).Distinct())
            db.Links.Add(new LinkRow { SourceId = l.SourceId, TargetId = l.TargetId, LinkType = l.LinkType });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    private static WorkItem Copy(WorkItem w) => new()
    {
        Id = w.Id, Type = w.Type, Title = w.Title, State = w.State, CreatedUtc = w.CreatedUtc,
        ChangedUtc = w.ChangedUtc, Rev = w.Rev, AreaPath = w.AreaPath, IterationId = w.IterationId,
        IterationPath = w.IterationPath, ParentId = w.ParentId, Estimate = w.Estimate, Severity = w.Severity,
        Reason = w.Reason, IsGone = w.IsGone,
    };

    public async Task<IReadOnlyDictionary<int, int>> GetStoredRevsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var result = await db.Revisions.GroupBy(r => r.WorkItemId)
            .Select(g => new { Id = g.Key, Max = g.Max(r => r.Rev) }).ToDictionaryAsync(x => x.Id, x => x.Max);
        foreach (var id in await db.WorkItems.Select(w => w.Id).ToListAsync())
            result.TryAdd(id, 0);
        return result;
    }

    public async Task<IReadOnlySet<int>> GetKnownIdsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return (await db.WorkItems.Select(w => w.Id).ToListAsync()).ToHashSet();
    }

    public async Task ReplaceRevisionsAsync(int workItemId, IReadOnlyCollection<Revision> revisions)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Revisions.Where(r => r.WorkItemId == workItemId).ExecuteDeleteAsync();
        db.Revisions.AddRange(revisions.Select(r => new RevisionRow
        {
            WorkItemId = workItemId, Rev = r.Rev, ChangedUtc = r.ChangedUtc, State = r.State,
            AssignedToKey = r.AssignedToKey, IterationId = r.IterationId, IterationPath = r.IterationPath,
            Estimate = r.Estimate,
        }));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task UpsertPeopleAsync(IReadOnlyCollection<(string Key, string DisplayName)> people)
    {
        await using var db = await factory.CreateDbContextAsync();
        foreach (var (key, name) in people.GroupBy(p => p.Key).Select(g => g.Last()))
        {
            var p = await db.People.FindAsync(key);
            if (p is null) db.People.Add(new Person { Key = key, DisplayName = name });
            else p.DisplayName = name;
        }
        await db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<Person>> GetPeopleAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.People.AsNoTracking().OrderBy(p => p.Key).ToListAsync();
    }

    public async Task SetPersonFlagsAsync(string key, bool isDeveloper, bool isActive, bool isMe)
    {
        await using var db = await factory.CreateDbContextAsync();
        var p = await db.People.FindAsync(key) ?? throw new InvalidOperationException($"Unknown person '{key}'.");
        if (isMe)
            foreach (var other in await db.People.Where(o => o.IsMe && o.Key != key).ToListAsync())
                other.IsMe = false;
        p.IsDeveloper = isDeveloper;
        p.IsActive = isActive;
        p.IsMe = isMe;
        await db.SaveChangesAsync();
    }

    public async Task ReplaceIterationsAsync(IReadOnlyCollection<IterationNode> nodes)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Iterations.ExecuteDeleteAsync();
        db.Iterations.AddRange(nodes.Select(n => new IterationRow
            { Id = n.Id, Path = n.Path, Name = n.Name, Start = n.Start, Finish = n.Finish }));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>The sprint calendar alone, without loading work items and revisions.</summary>
    public async Task<SprintCalendar> GetCalendarAsync(TrackerSettings settings)
    {
        await using var db = await factory.CreateDbContextAsync();
        var nodes = (await db.Iterations.AsNoTracking().ToListAsync())
            .Select(n => new IterationNode(n.Id, n.Path, n.Name, n.Start, n.Finish)).ToList();
        return SprintCalendar.Build(nodes, settings.IterationRootPath);
    }

    /// <summary>Every distinct (type, state) pair on stored work items, and on stored revisions paired with their work
    /// item's type. A revision whose item is not stored is left out. Pairs compare ordinally; no order is promised.
    /// </summary>
    public async Task<IReadOnlyList<(string Type, string State)>> GetTypeStatesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var fromItems = db.WorkItems.Select(w => new { w.Type, w.State });
        var fromRevisions = db.Revisions.Join(db.WorkItems, r => r.WorkItemId, w => w.Id, (r, w) => new { w.Type, r.State });
        return (await fromItems.Union(fromRevisions).ToListAsync()).Select(p => (p.Type, p.State)).ToList();
    }

    public async Task<bool> HasWorkItemsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.WorkItems.AnyAsync();
    }

    public async Task<Snapshot> LoadSnapshotAsync(TrackerSettings settings)
    {
        await using var db = await factory.CreateDbContextAsync();
        var items = await db.WorkItems.AsNoTracking().ToDictionaryAsync(w => w.Id);
        var links = (await db.Links.AsNoTracking().ToListAsync())
            .Select(l => new WorkItemLink(l.SourceId, l.TargetId, l.LinkType)).ToList();
        var revisions = (await db.Revisions.AsNoTracking().OrderBy(r => r.WorkItemId).ThenBy(r => r.Rev).ToListAsync())
            .Select(r => new Revision(r.WorkItemId, r.Rev, r.ChangedUtc, r.State, r.AssignedToKey, r.IterationId,
                r.IterationPath, r.Estimate)).ToList();
        var nodes = (await db.Iterations.AsNoTracking().ToListAsync())
            .Select(n => new IterationNode(n.Id, n.Path, n.Name, n.Start, n.Finish)).ToList();
        var developers = (await db.People.Where(p => p.IsDeveloper).Select(p => p.Key).ToListAsync()).ToHashSet();
        var reviews = await LoadEffectiveReviewsAsync(db);

        return new Snapshot
        {
            Items = items,
            LinksBySource = links.ToLookup(l => l.SourceId),
            RevisionsByItem = revisions.ToLookup(r => r.WorkItemId),
            Calendar = SprintCalendar.Build(nodes, settings.IterationRootPath),
            DeveloperKeys = developers,
            Reviews = reviews.ToDictionary(r => r.BugId),
        };
    }

    public async Task ReplaceAttributionsAsync(IReadOnlyCollection<Attribution> attributions)
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Shares.ExecuteDeleteAsync();
        await db.Attributions.ExecuteDeleteAsync();
        foreach (var a in attributions)
        {
            db.Attributions.Add(new AttributionRow
            {
                BugId = a.BugId, Status = a.Status, Method = a.Method, Rule = a.Rule, ReviewReason = a.ReviewReason,
                OutOfScopeReason = a.OutOfScopeReason, Deferred = a.Deferred,
                FoundSprintIterationId = a.FoundSprintIterationId,
            });
            db.Shares.AddRange(a.Shares.Select(s => new ShareRow
            {
                BugId = s.BugId, CauseItemId = s.CauseItemId, DeveloperKey = s.DeveloperKey,
                SprintIterationId = s.SprintIterationId, Weight = s.Weight, LagDays = s.LagDays,
            }));
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<IReadOnlyList<Attribution>> GetAttributionsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var shares = (await db.Shares.AsNoTracking().OrderBy(s => s.Id).ToListAsync())
            .ToLookup(s => s.BugId);
        return (await db.Attributions.AsNoTracking().OrderBy(a => a.BugId).ToListAsync())
            .Select(a => new Attribution(a.BugId, a.Status, a.Method, a.Rule, a.ReviewReason, a.OutOfScopeReason,
                a.Deferred, a.FoundSprintIterationId,
                shares[a.BugId].Select(s => new AttributionShare(s.BugId, s.CauseItemId, s.DeveloperKey,
                    s.SprintIterationId, s.Weight, s.LagDays)).ToList()))
            .ToList();
    }

    public async Task SaveReviewAsync(ReviewDecision d)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Reviews.Add(new ReviewRow
        {
            BugId = d.BugId, Outcome = d.Outcome, ChoicesJson = JsonSerializer.Serialize(d.Choices, Json),
            DecidedUtc = d.DecidedUtc, CandidateSnapshotJson = d.CandidateSnapshotJson,
            SpotCheckRule = d.SpotCheckRule, SpotCheckPickItemId = d.SpotCheckPickItemId,
        });
        await db.SaveChangesAsync();
    }

    private static ReviewDecision ToDecision(ReviewRow r) => new(r.BugId, r.Outcome,
        JsonSerializer.Deserialize<List<ReviewChoice>>(r.ChoicesJson, Json) ?? [], r.DecidedUtc,
        r.CandidateSnapshotJson, r.SpotCheckRule, r.SpotCheckPickItemId);

    private static async Task<List<ReviewDecision>> LoadEffectiveReviewsAsync(TrackerDbContext db)
    {
        var rows = await db.Reviews.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        return rows.GroupBy(r => r.BugId).Select(g => ToDecision(g.Last())).OrderBy(d => d.BugId).ToList();
    }

    public async Task<IReadOnlyList<ReviewDecision>> GetReviewsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await LoadEffectiveReviewsAsync(db);
    }

    public async Task<IReadOnlyList<ReviewDecision>> GetReviewLogAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return (await db.Reviews.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Select(ToDecision).ToList();
    }

    public async Task SaveSpotCheckSamplesAsync(IReadOnlyCollection<SpotCheckSample> samples)
    {
        await using var db = await factory.CreateDbContextAsync();
        foreach (var s in samples.GroupBy(s => s.BugId).Select(g => g.Last()))
        {
            var row = await db.SpotChecks.FindAsync(s.BugId);
            if (row is null)
                db.SpotChecks.Add(new SpotCheckRow
                    { BugId = s.BugId, Rule = s.Rule, PickItemId = s.PickItemId, SampledUtc = s.SampledUtc });
            else
            {
                row.Rule = s.Rule;
                row.PickItemId = s.PickItemId;
                row.SampledUtc = s.SampledUtc;
            }
        }
        await db.SaveChangesAsync();
    }

    public async Task<SpotCheckSample?> GetSpotCheckSampleAsync(int bugId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var r = await db.SpotChecks.AsNoTracking().FirstOrDefaultAsync(s => s.BugId == bugId);
        return r is null ? null : new SpotCheckSample(r.BugId, r.Rule, r.PickItemId, r.SampledUtc);
    }

    public async Task DeleteSpotCheckSampleAsync(int bugId)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.SpotChecks.Where(s => s.BugId == bugId).ExecuteDeleteAsync();
    }

    public async Task<IReadOnlyList<Note>> GetNotesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return (await db.Notes.AsNoTracking().OrderBy(n => n.Date).ThenBy(n => n.Id).ToListAsync())
            .Select(n => new Note(n.Id, n.Date, n.Text)).ToList();
    }

    public async Task<Note> AddNoteAsync(DateOnly date, string text)
    {
        await using var db = await factory.CreateDbContextAsync();
        var row = new NoteRow { Date = date, Text = text };
        db.Notes.Add(row);
        await db.SaveChangesAsync();
        return new Note(row.Id, row.Date, row.Text);
    }

    public async Task DeleteNoteAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Notes.Where(n => n.Id == id).ExecuteDeleteAsync();
    }

    public async Task<ScanRun> AddScanRunAsync(ScanRun run)
    {
        await using var db = await factory.CreateDbContextAsync();
        var row = new ScanRunRow
        {
            Kind = run.Kind, StartedUtc = run.StartedUtc, FinishedUtc = run.FinishedUtc, Result = run.Result,
            ItemsFetched = run.ItemsFetched, RevisionsFetched = run.RevisionsFetched, Error = run.Error,
            Detail = run.Detail,
        };
        db.ScanRuns.Add(row);
        await db.SaveChangesAsync();
        return run with { Id = row.Id };
    }

    public async Task<IReadOnlyList<ScanRun>> GetRecentScanRunsAsync(int count)
    {
        await using var db = await factory.CreateDbContextAsync();
        return (await db.ScanRuns.AsNoTracking().OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id)
                .Take(count).ToListAsync())
            .Select(r => new ScanRun(r.Id, r.Kind, r.StartedUtc, r.FinishedUtc, r.Result, r.ItemsFetched,
                r.RevisionsFetched, r.Error, r.Detail)).ToList();
    }

    public async Task<ScanState> GetScanStateAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await ReadKeyAsync<ScanState>(db, ScanStateKey) ?? new ScanState(null, null, null, false, null);
    }

    public async Task SaveScanStateAsync(ScanState state)
    {
        await using var db = await factory.CreateDbContextAsync();
        await WriteKeyAsync(db, ScanStateKey, state);
    }

    public async Task MarkGoneAsync(IReadOnlyCollection<int> ids)
    {
        await using var db = await factory.CreateDbContextAsync();
        var list = ids.ToList();
        await db.WorkItems.Where(w => list.Contains(w.Id)).ExecuteUpdateAsync(s => s.SetProperty(w => w.IsGone, true));
    }

    public async Task ResetDataAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Shares.ExecuteDeleteAsync();
        await db.Attributions.ExecuteDeleteAsync();
        await db.Reviews.ExecuteDeleteAsync();
        await db.SpotChecks.ExecuteDeleteAsync();
        await db.Links.ExecuteDeleteAsync();
        await db.Revisions.ExecuteDeleteAsync();
        await db.WorkItems.ExecuteDeleteAsync();
        await db.People.ExecuteDeleteAsync();
        await db.Iterations.ExecuteDeleteAsync();
        await db.Notes.ExecuteDeleteAsync();
        await db.ScanRuns.ExecuteDeleteAsync();
        await db.KeyValues.Where(k => k.Key != SettingsKey).ExecuteDeleteAsync();
        await tx.CommitAsync();
    }
}
