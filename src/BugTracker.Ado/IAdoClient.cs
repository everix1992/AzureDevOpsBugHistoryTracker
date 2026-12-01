using BugTracker.Core.Model;

namespace BugTracker.Ado;

public interface IAdoClient
{
    Task<IReadOnlyList<int>> FindChangedSinceAsync(IReadOnlyCollection<string> types, DateOnly since, CancellationToken ct);
    Task<IReadOnlyList<int>> FindCreatedBetweenAsync(IReadOnlyCollection<string> types, DateOnly fromInclusive, DateOnly toExclusive, CancellationToken ct);
    Task<IReadOnlyList<AdoWorkItem>> GetWorkItemsAsync(IReadOnlyCollection<int> ids, CancellationToken ct);
    Task<IReadOnlyList<AdoRevision>> GetRevisionsAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<IterationNode>> GetIterationsAsync(CancellationToken ct);
    Task<IReadOnlyList<string>> GetStatesAsync(string workItemType, CancellationToken ct);

    /// <summary>Waits this client instance has made because of rate limiting.</summary>
    int ThrottleWaits { get; }
}
