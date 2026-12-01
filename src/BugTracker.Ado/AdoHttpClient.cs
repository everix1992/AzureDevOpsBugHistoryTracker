using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BugTracker.Core.Model;

namespace BugTracker.Ado;

public static class AdoUrl
{
    public static bool IsAllowedProjectUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return false;
        var host = uri.Host;
        var segments = ProjectSegments(uri).Count;
        if (host == "dev.azure.com") return segments >= 2;
        return host.EndsWith(".visualstudio.com", StringComparison.Ordinal) && host.Length > ".visualstudio.com".Length && segments >= 1;
    }

    public static string ProjectName(string projectUrl)
    {
        var segments = ProjectSegments(new Uri(projectUrl));
        return Uri.UnescapeDataString(segments[^1]);
    }

    internal static List<string> ProjectSegments(Uri uri)
    {
        var segments = new List<string>();
        foreach (var s in uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (s.StartsWith('_')) break;
            segments.Add(s);
        }
        return segments;
    }
}

public sealed class AdoHttpClient : IAdoClient
{
    private const int WiqlLimit = 20000;
    private const int BatchSize = 200;
    private const int PageSize = 200;
    private const int IterationDepth = 14;
    private const int MaxRetries = 5;
    private const double MaxWaitSeconds = 300;
    private const double DefaultWaitSeconds = 30;

    private readonly HttpClient _http;
    private readonly string _project;
    private readonly string _org;
    private readonly string _authorization;
    private readonly TimeSpan _minSpacing;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _lastSent;
    private DateTimeOffset? _retryAfterUntil;
    private DateTimeOffset? _nearLimitUntil;

    public int ThrottleWaits { get; private set; }

    public AdoHttpClient(HttpClient http, string projectUrl, string pat, int maxRequestsPerMinute = 120,
                         Func<TimeSpan, CancellationToken, Task>? delay = null, TimeProvider? time = null)
    {
        if (!AdoUrl.IsAllowedProjectUrl(projectUrl))
            throw new ArgumentException("Project URL must be https://dev.azure.com/{org}/{project} or https://{name}.visualstudio.com/{project}.", nameof(projectUrl));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRequestsPerMinute, 1);

        var uri = new Uri(projectUrl);
        var segments = AdoUrl.ProjectSegments(uri);
        var root = uri.GetLeftPart(UriPartial.Authority);
        _project = root + "/" + string.Join('/', segments);
        _org = root + (segments.Count > 1 ? "/" + string.Join('/', segments.Take(segments.Count - 1)) : "");
        _http = http;
        _authorization = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + pat));
        _minSpacing = TimeSpan.FromSeconds(60.0 / maxRequestsPerMinute);
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _time = time ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<int>> FindChangedSinceAsync(IReadOnlyCollection<string> types, DateOnly since, CancellationToken ct) =>
        await Wiql(types, $"[System.ChangedDate] >= '{Date(since)}'", ct);

    public async Task<IReadOnlyList<int>> FindCreatedBetweenAsync(IReadOnlyCollection<string> types, DateOnly fromInclusive, DateOnly toExclusive, CancellationToken ct) =>
        await Wiql(types, $"[System.CreatedDate] >= '{Date(fromInclusive)}' AND [System.CreatedDate] < '{Date(toExclusive)}'", ct);

    public async Task<IReadOnlyList<AdoWorkItem>> GetWorkItemsAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var result = new List<AdoWorkItem>();
        foreach (var batch in ids.Chunk(BatchSize))
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["ids"] = batch, ["$expand"] = "Relations", ["errorPolicy"] = "Omit" });
            var root = await SendAsync(() => Post($"{_org}/_apis/wit/workitemsbatch?api-version=7.1", body), ct);
            foreach (var entry in root.GetProperty("value").EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Null) continue;
                result.Add(new AdoWorkItem(entry.GetProperty("id").GetInt32(), entry.GetProperty("rev").GetInt32(), Fields(entry), Relations(entry)));
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<AdoRevision>> GetRevisionsAsync(int id, CancellationToken ct)
    {
        var result = new List<AdoRevision>();
        while (true)
        {
            var url = $"{_org}/_apis/wit/workItems/{id}/revisions?$top={PageSize}&$skip={result.Count}&api-version=7.1";
            var root = await SendAsync(() => Get(url), ct);
            var page = root.GetProperty("value");
            foreach (var entry in page.EnumerateArray())
                result.Add(new AdoRevision(entry.GetProperty("id").GetInt32(), entry.GetProperty("rev").GetInt32(), Fields(entry)));
            if (page.GetArrayLength() < PageSize) return result;
        }
    }

    public async Task<IReadOnlyList<IterationNode>> GetIterationsAsync(CancellationToken ct)
    {
        var root = await SendAsync(() => Get($"{_project}/_apis/wit/classificationnodes/iterations?$depth={IterationDepth}&api-version=7.1"), ct);
        var nodes = new List<IterationNode>();
        Flatten(root, 0, nodes);
        return nodes;
    }

    public async Task<IReadOnlyList<string>> GetStatesAsync(string workItemType, CancellationToken ct)
    {
        var root = await SendAsync(() => Get($"{_project}/_apis/wit/workitemtypes/{Uri.EscapeDataString(workItemType)}/states?api-version=7.1"), ct);
        return root.GetProperty("value").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToList();
    }

    private async Task<IReadOnlyList<int>> Wiql(IReadOnlyCollection<string> types, string dateClause, CancellationToken ct)
    {
        if (types.Count == 0) return [];
        var typeList = string.Join(",", types.Select(t => "'" + t.Replace("'", "''") + "'"));
        var query = $"SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] IN ({typeList}) AND {dateClause}";
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["query"] = query });
        var root = await SendAsync(() => Post($"{_project}/_apis/wit/wiql?api-version=7.1", body), ct);
        var ids = root.GetProperty("workItems").EnumerateArray().Select(w => w.GetProperty("id").GetInt32()).ToList();
        if (ids.Count >= WiqlLimit) throw new AdoRequestException("Azure DevOps query result truncated at 20,000 items; narrow the date range.");
        return ids;
    }

    private static string Date(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static HttpRequestMessage Get(string url) => new(HttpMethod.Get, url);

    private static HttpRequestMessage Post(string url, string json) =>
        new(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Dictionary<string, JsonElement> Fields(JsonElement entry) =>
        entry.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object
            ? f.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            : [];

    private static List<AdoRelation> Relations(JsonElement entry)
    {
        var result = new List<AdoRelation>();
        if (!entry.TryGetProperty("relations", out var rels) || rels.ValueKind != JsonValueKind.Array) return result;
        foreach (var r in rels.EnumerateArray())
        {
            var rel = r.GetProperty("rel").GetString() ?? "";
            if (!rel.StartsWith("System.LinkTypes.", StringComparison.Ordinal)) continue;
            var url = r.GetProperty("url").GetString() ?? "";
            if (int.TryParse(url[(url.LastIndexOf('/') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var target))
                result.Add(new AdoRelation(rel, target));
        }
        return result;
    }

    private static void Flatten(JsonElement node, int depth, List<IterationNode> into)
    {
        var hasChildren = node.TryGetProperty("hasChildren", out var h) && h.ValueKind == JsonValueKind.True;
        if (depth >= IterationDepth && hasChildren)
            throw new AdoRequestException("Azure DevOps iteration tree deeper than expected; the tree was cut short.");

        DateOnly? start = null, finish = null;
        if (node.TryGetProperty("attributes", out var attrs))
        {
            start = UtcDate(attrs, "startDate");
            finish = UtcDate(attrs, "finishDate");
        }
        into.Add(new IterationNode(node.GetProperty("id").GetInt32(),
            AdoMapper.NormalizeIterationPath(node.GetProperty("path").GetString() ?? ""),
            node.GetProperty("name").GetString() ?? "", start, finish));

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray()) Flatten(child, depth + 1, into);
    }

    private static DateOnly? UtcDate(JsonElement attrs, string name) =>
        attrs.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? DateOnly.FromDateTime(DateTime.Parse(v.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal))
            : null;

    private async Task<JsonElement> SendAsync(Func<HttpRequestMessage> makeRequest, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var waitedBeforeSend = await WaitForPendingThrottle(ct);
            for (var retries = 0; ; retries++)
            {
                if (!waitedBeforeSend) await Pace(ct);
                waitedBeforeSend = false;

                using var request = makeRequest();
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _authorization);
                _lastSent = _time.GetUtcNow();
                using var response = await _http.SendAsync(request, ct);
                var status = response.StatusCode;

                if ((int)status is >= 300 and < 400)
                    throw new AdoRequestException($"Azure DevOps answered with a redirect ({(int)status}); redirects are not followed.", status);
                if (status == HttpStatusCode.TooManyRequests)
                {
                    if (retries >= MaxRetries)
                        throw new AdoRequestException("Azure DevOps kept answering 429 Too Many Requests; giving up.", status);
                    await ThrottleWait(RetryAfter(response) ?? TimeSpan.FromSeconds(DefaultWaitSeconds), ct);
                    waitedBeforeSend = true;
                    continue;
                }
                if (status is HttpStatusCode.Unauthorized or HttpStatusCode.NonAuthoritativeInformation)
                    throw new AdoAuthenticationException($"Azure DevOps rejected the credentials or asked for sign-in (status {(int)status}).");
                if (!response.IsSuccessStatusCode)
                    throw new AdoRequestException($"Azure DevOps request failed with status {(int)status}.", status);

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (mediaType.Length > 0 && !mediaType.EndsWith("json", StringComparison.OrdinalIgnoreCase))
                    throw new AdoAuthenticationException("Azure DevOps returned a non-JSON response, which usually means a sign-in page.");
                RememberThrottleHints(response);
                var text = await response.Content.ReadAsStringAsync(ct);
                try
                {
                    return JsonDocument.Parse(text).RootElement.Clone();
                }
                catch (JsonException)
                {
                    throw new AdoAuthenticationException("Azure DevOps returned a non-JSON response, which usually means a sign-in page.");
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> WaitForPendingThrottle(CancellationToken ct)
    {
        var waited = false;
        foreach (var until in new[] { _retryAfterUntil, _nearLimitUntil })
        {
            if (until is null) continue;
            var remaining = until.Value - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero) continue;
            await ThrottleWait(remaining, ct);
            waited = true;
        }
        _retryAfterUntil = null;
        _nearLimitUntil = null;
        return waited;
    }

    private async Task ThrottleWait(TimeSpan wait, CancellationToken ct)
    {
        ThrottleWaits++;
        await _delay(wait, ct);
    }

    private async Task Pace(CancellationToken ct)
    {
        if (_lastSent is null) return;
        var spare = _minSpacing - (_time.GetUtcNow() - _lastSent.Value);
        if (spare > TimeSpan.Zero) await _delay(spare, ct);
    }

    private static TimeSpan Cap(TimeSpan wait) =>
        wait < TimeSpan.Zero ? TimeSpan.Zero : wait > TimeSpan.FromSeconds(MaxWaitSeconds) ? TimeSpan.FromSeconds(MaxWaitSeconds) : wait;

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null) return null;
        var wait = header.Delta ?? (header.Date is { } date ? date - _time.GetUtcNow() : (TimeSpan?)null);
        return wait is null ? null : Cap(wait.Value);
    }

    private void RememberThrottleHints(HttpResponseMessage response)
    {
        var now = _time.GetUtcNow();
        if (RetryAfter(response) is { } retryAfter && retryAfter > TimeSpan.Zero) _retryAfterUntil = now + retryAfter;

        if (!TryLong(response, "X-RateLimit-Remaining", out var remaining) || !TryLong(response, "X-RateLimit-Limit", out var limit) || limit <= 0)
            return;
        if (remaining * 5 >= limit) return;
        var wait = TimeSpan.FromSeconds(DefaultWaitSeconds);
        if (TryLong(response, "X-RateLimit-Reset", out var reset))
            wait = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(reset, 0, 253402300799)) - now;
        _nearLimitUntil = now + Cap(wait);
    }

    private static bool TryLong(HttpResponseMessage response, string header, out long value)
    {
        value = 0;
        return response.Headers.TryGetValues(header, out var values)
            && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
