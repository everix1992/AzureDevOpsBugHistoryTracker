using System.Globalization;
using BugTracker.Core.Engine;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Core.Sprints;

namespace BugTracker.Core.Tests;

/// <summary>Fluent attribution fixture. Dates are "yyyy-MM-dd" read as UTC midnight; sprint ids are iteration ids.
/// History is generated New → Coding → Awaiting Test, and the builder throws on a chronologically impossible fixture.</summary>
public sealed class SnapshotBuilder
{
    public const string StoryType = "User Story";
    public const string BugType = "Bug";
    public const string FeatureType = "Feature";

    public const string New = "New";
    public const string Coding = "Coding";
    public const string AwaitingTest = "Awaiting Test";
    public const string Closed = "Closed";
    public const string Discarded = "Discarded";
    public const string Paused = "Paused";

    private const string Project = "Demo";
    private const string DefaultCreated = "2026-01-01";

    private sealed record ItemSpec(int Id, string Type, int? ParentId, DateTime CreatedUtc, string? State,
        string? Reason, bool Gone, string AreaPath);

    private sealed record PlannedRevision(string State, string? AssignedTo, DateTime At, int? SprintId);

    private readonly List<IterationNode> _sprints = [];
    private readonly Dictionary<int, ItemSpec> _items = [];
    private readonly Dictionary<int, List<PlannedRevision>> _history = [];
    private readonly List<WorkItemLink> _links = [];
    private readonly HashSet<string> _developers = [];
    private readonly Dictionary<int, ReviewDecision> _reviews = [];
    private TrackerSettings _settings = DefaultSettings();

    public SnapshotBuilder Sprint(int id, string name, string start, string finish)
    {
        _sprints.Add(new IterationNode(id, $@"{Project}\{name}", name,
            DateOnly.FromDateTime(Utc(start)), DateOnly.FromDateTime(Utc(finish))));
        return this;
    }

    public SnapshotBuilder Feature(int id, int? parent = null)
        => Add(new ItemSpec(id, FeatureType, parent, Utc(DefaultCreated), null, null, false, Project), null, null);

    public SnapshotBuilder Story(int id, int? parent = null, string created = DefaultCreated, string[]? devBy = null,
        int? devSprint = null, string? state = null, bool gone = false)
        => Add(new ItemSpec(id, StoryType, parent, Utc(created), state, null, gone, Project), devBy, devSprint);

    public SnapshotBuilder Bug(int id, int? parent = null, string created = DefaultCreated, int[]? related = null,
        string? state = null, string? reason = null, bool gone = false, string[]? devBy = null, int? devSprint = null,
        string area = Project)
    {
        Add(new ItemSpec(id, BugType, parent, Utc(created), state, reason, gone, area), devBy, devSprint);
        foreach (var target in related ?? [])
            _links.Add(new WorkItemLink(id, target, LinkTypes.Related));
        return this;
    }

    /// <summary>Appends a revision to an item already added; it may not be dated before the item's latest revision.</summary>
    public SnapshotBuilder Revision(int itemId, string state, string? assignedTo, string at, int? sprint = null)
    {
        var history = _history[itemId];
        var when = Utc(at);
        if (when < history[^1].At)
            throw new ArgumentException($"Revision of {itemId} on {at} is before its latest revision.", nameof(at));
        history.Add(new PlannedRevision(state, assignedTo, when, sprint));
        return this;
    }

    public SnapshotBuilder Developers(params string[] keys)
    {
        _developers.UnionWith(keys);
        return this;
    }

    public SnapshotBuilder Review(ReviewDecision decision)
    {
        _reviews[decision.BugId] = decision;
        return this;
    }

    public SnapshotBuilder Settings(Func<TrackerSettings, TrackerSettings> change)
    {
        _settings = change(_settings);
        return this;
    }

    public (Snapshot Snapshot, TrackerSettings Settings) Build()
    {
        var items = new Dictionary<int, WorkItem>();
        var revisions = new List<Revision>();
        foreach (var spec in _items.Values)
        {
            var history = new List<PlannedRevision>(_history[spec.Id]);
            if (spec.State is { } state && state != history[^1].State)
                history.Add(history[^1] with { State = state });

            var last = history[^1];
            items[spec.Id] = new WorkItem
            {
                Id = spec.Id,
                Type = spec.Type,
                Title = $"{spec.Type} {spec.Id}",
                State = last.State,
                CreatedUtc = spec.CreatedUtc,
                ChangedUtc = last.At,
                Rev = history.Count,
                AreaPath = spec.AreaPath,
                IterationId = last.SprintId,
                IterationPath = PathOf(last.SprintId),
                ParentId = spec.ParentId,
                Reason = spec.Reason,
                IsGone = spec.Gone,
            };
            revisions.AddRange(history.Select((r, i) =>
                new Revision(spec.Id, i + 1, r.At, r.State, r.AssignedTo, r.SprintId, PathOf(r.SprintId), null)));
        }

        var snapshot = new Snapshot
        {
            Items = items,
            LinksBySource = _links.ToLookup(l => l.SourceId),
            RevisionsByItem = revisions.ToLookup(r => r.WorkItemId),
            Calendar = SprintCalendar.Build(_sprints, _settings.IterationRootPath),
            DeveloperKeys = new HashSet<string>(_developers),
            Reviews = new Dictionary<int, ReviewDecision>(_reviews),
        };
        return (snapshot, _settings);
    }

    private SnapshotBuilder Add(ItemSpec spec, string[]? devBy, int? devSprint)
    {
        if (_items.ContainsKey(spec.Id))
            throw new ArgumentException($"Item {spec.Id} is already defined.");
        _items[spec.Id] = spec;
        _history[spec.Id] = Development(spec, devBy, devSprint);
        return this;
    }

    private List<PlannedRevision> Development(ItemSpec spec, string[]? devBy, int? devSprint)
    {
        if (devBy is null && devSprint is null)
            return [new PlannedRevision(New, null, spec.CreatedUtc, null)];
        if (devBy is not { Length: > 0 } || devSprint is not { } sprintId)
            throw new ArgumentException($"Item {spec.Id} needs both devBy and devSprint, or neither.");

        var sprint = _sprints.SingleOrDefault(n => n.Id == sprintId)
            ?? throw new ArgumentException($"Sprint {sprintId} is not defined.");
        var finish = sprint.Finish!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        if (spec.CreatedUtc > finish)
            throw new ArgumentException($"Item {spec.Id} is created after sprint {sprintId} ends.");
        var start = sprint.Start!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        if (start < spec.CreatedUtc) start = spec.CreatedUtc;

        var history = new List<PlannedRevision> { new(New, null, spec.CreatedUtc, sprintId) };
        history.AddRange(devBy.Select(dev => new PlannedRevision(Coding, dev, start, sprintId)));
        history.Add(new PlannedRevision(AwaitingTest, devBy[^1], finish, sprintId));
        return history;
    }

    private string PathOf(int? sprintId)
        => _sprints.SingleOrDefault(n => n.Id == sprintId)?.Path ?? Project;

    private static DateTime Utc(string date)
        => DateTime.SpecifyKind(DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), DateTimeKind.Utc);

    private static TrackerSettings DefaultSettings()
    {
        var states = new Dictionary<string, StateCategory>
        {
            [New] = StateCategory.New,
            [Coding] = StateCategory.InDevelopment,
            [AwaitingTest] = StateCategory.Resolved,
            [Closed] = StateCategory.Closed,
            [Discarded] = StateCategory.Ignored,
            [Paused] = StateCategory.OnHold,
        };
        return new TrackerSettings
        {
            TrackingStartDate = new DateOnly(2026, 1, 1),
            BugTypes = [BugType],
            StoryTypes = [StoryType],
            States = new() { [StoryType] = new(states), [BugType] = new(states) },
        };
    }
}
