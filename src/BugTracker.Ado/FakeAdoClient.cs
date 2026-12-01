using System.Globalization;
using System.Text.Json;
using BugTracker.Core.Model;

namespace BugTracker.Ado;

public sealed class FakeAdoClient : IAdoClient
{
    public List<AdoWorkItem> Items { get; } = [];
    public Dictionary<int, List<AdoRevision>> Revisions { get; } = [];
    public List<IterationNode> Iterations { get; } = [];
    public Dictionary<string, List<string>> States { get; } = [];
    public Exception? FailWith { get; set; }
    public int ThrottleWaits { get; set; }
    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<int>> FindChangedSinceAsync(IReadOnlyCollection<string> types, DateOnly since, CancellationToken ct) =>
        Run("FindChangedSince", () => Ids(types, i => DateOf(i, "System.ChangedDate") >= since));

    public Task<IReadOnlyList<int>> FindCreatedBetweenAsync(IReadOnlyCollection<string> types, DateOnly fromInclusive, DateOnly toExclusive, CancellationToken ct) =>
        Run("FindCreatedBetween", () => Ids(types, i =>
        {
            var created = DateOf(i, "System.CreatedDate");
            return created >= fromInclusive && created < toExclusive;
        }));

    public Task<IReadOnlyList<AdoWorkItem>> GetWorkItemsAsync(IReadOnlyCollection<int> ids, CancellationToken ct) =>
        Run("GetWorkItems", () => (IReadOnlyList<AdoWorkItem>)Items.Where(i => ids.Contains(i.Id)).ToList());

    public Task<IReadOnlyList<AdoRevision>> GetRevisionsAsync(int id, CancellationToken ct) =>
        Run($"GetRevisions:{id}", () => (IReadOnlyList<AdoRevision>)(Revisions.TryGetValue(id, out var r) ? r.ToList() : []));

    public Task<IReadOnlyList<IterationNode>> GetIterationsAsync(CancellationToken ct) =>
        Run("GetIterations", () => (IReadOnlyList<IterationNode>)Iterations.ToList());

    public Task<IReadOnlyList<string>> GetStatesAsync(string workItemType, CancellationToken ct) =>
        Run($"GetStates:{workItemType}", () => (IReadOnlyList<string>)(States.TryGetValue(workItemType, out var s) ? s.ToList() : []));

    private Task<T> Run<T>(string call, Func<T> body)
    {
        Calls.Add(call);
        return FailWith is not null ? Task.FromException<T>(FailWith) : Task.FromResult(body());
    }

    private IReadOnlyList<int> Ids(IReadOnlyCollection<string> types, Func<AdoWorkItem, bool> when) =>
        Items.Where(i => i.Fields.TryGetValue("System.WorkItemType", out var t) && types.Contains(t.GetString() ?? "") && when(i))
            .Select(i => i.Id).OrderBy(id => id).ToList();

    private static DateOnly DateOf(AdoWorkItem item, string field) =>
        item.Fields.TryGetValue(field, out var v) && v.ValueKind == JsonValueKind.String
            ? DateOnly.FromDateTime(DateTime.Parse(v.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal))
            : DateOnly.MinValue;
}
