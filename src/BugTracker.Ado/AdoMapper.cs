using System.Globalization;
using System.Text.Json;
using BugTracker.Core.Model;

namespace BugTracker.Ado;

public static class AdoMapper
{
    public static WorkItem ToWorkItem(AdoWorkItem item, string estimateField) => new()
    {
        Id = item.Id,
        Type = Str(item.Fields, "System.WorkItemType") ?? "",
        Title = Str(item.Fields, "System.Title") ?? "",
        State = Str(item.Fields, "System.State") ?? "",
        CreatedUtc = Date(item.Fields, "System.CreatedDate"),
        ChangedUtc = Date(item.Fields, "System.ChangedDate"),
        Rev = item.Rev,
        AreaPath = Str(item.Fields, "System.AreaPath") ?? "",
        IterationId = Int(item.Fields, "System.IterationId"),
        IterationPath = Str(item.Fields, "System.IterationPath") ?? "",
        ParentId = item.Relations.FirstOrDefault(r => r.Rel == LinkTypes.Parent)?.TargetId,
        Estimate = Num(item.Fields, estimateField),
        Severity = Str(item.Fields, "Microsoft.VSTS.Common.Severity"),
        Reason = Str(item.Fields, "System.Reason"),
        IsGone = false,
    };

    public static IReadOnlyList<WorkItemLink> ToLinks(AdoWorkItem item) =>
        item.Relations.Select(r => new WorkItemLink(item.Id, r.TargetId, r.Rel)).ToList();

    public static Revision ToRevision(AdoRevision revision, string estimateField) => new(
        revision.Id,
        revision.Rev,
        Date(revision.Fields, "System.ChangedDate"),
        Str(revision.Fields, "System.State") ?? "",
        ToPerson(revision)?.Key,
        Int(revision.Fields, "System.IterationId"),
        Str(revision.Fields, "System.IterationPath") ?? "",
        Num(revision.Fields, estimateField));

    public static string? ProjectOf(AdoWorkItem item) => Str(item.Fields, "System.TeamProject");

    public static (string Key, string DisplayName)? ToPerson(AdoRevision revision)
    {
        if (!revision.Fields.TryGetValue("System.AssignedTo", out var value)) return null;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var s = value.GetString();
                return string.IsNullOrWhiteSpace(s) ? null : (s, s);
            case JsonValueKind.Object:
                var id = Prop(value, "id");
                var unique = Prop(value, "uniqueName");
                var display = Prop(value, "displayName");
                var key = id ?? unique ?? display;
                return key is null ? null : (key, display ?? key);
            default:
                return null;
        }
    }

    public static string NormalizeIterationPath(string classificationNodePath)
    {
        var segments = classificationNodePath.Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count >= 2 && segments[1].Equals("Iteration", StringComparison.OrdinalIgnoreCase)) segments.RemoveAt(1);
        return string.Join('\\', segments);
    }

    private static string? Prop(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
            ? p.GetString() : null;

    private static string? Str(IReadOnlyDictionary<string, JsonElement> f, string name) =>
        f.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTime Date(IReadOnlyDictionary<string, JsonElement> f, string name) =>
        Str(f, name) is { } s
            ? DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)
            : default;

    private static int? Int(IReadOnlyDictionary<string, JsonElement> f, string name) =>
        f.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static double? Num(IReadOnlyDictionary<string, JsonElement> f, string name) =>
        f.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
