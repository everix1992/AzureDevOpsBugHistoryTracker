using System.Text.Json;

namespace BugTracker.Ado;

public sealed record AdoRelation(string Rel, int TargetId);

public sealed record AdoWorkItem(int Id, int Rev, IReadOnlyDictionary<string, JsonElement> Fields, IReadOnlyList<AdoRelation> Relations);

public sealed record AdoRevision(int Id, int Rev, IReadOnlyDictionary<string, JsonElement> Fields);
