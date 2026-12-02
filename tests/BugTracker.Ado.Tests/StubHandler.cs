using System.Net;
using System.Text;

namespace BugTracker.Ado.Tests;

public sealed record RecordedRequest(HttpMethod Method, string Url, string Body, IReadOnlyDictionary<string, string> Headers);

public sealed class StubHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _queue = new();
    public Func<HttpRequestMessage, HttpResponseMessage>? Default { get; set; }
    public List<RecordedRequest> Requests { get; } = [];

    public StubHandler Enqueue(HttpResponseMessage response) { _queue.Enqueue(_ => response); return this; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsoluteUri, body, headers));
        if (_queue.Count > 0) return _queue.Dequeue()(request);
        if (Default is not null) return Default(request);
        throw new InvalidOperationException("No stub response queued for " + request.RequestUri);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Fixture(string name, HttpStatusCode status = HttpStatusCode.OK) =>
        Json(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)), status);

    public static HttpResponseMessage States() => Fixture("states.json");
}

public sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

public sealed class Rig
{
    public const string Project = "https://dev.azure.com/demo-org/Demo";
    public const string Org = "https://dev.azure.com/demo-org";
    public const string Pat = "secret-pat-value-123";

    public StubHandler Handler { get; } = new();
    public FakeTime Time { get; } = new();
    public List<TimeSpan> Delays { get; } = [];
    public AdoHttpClient Client { get; }

    public Rig(bool delayAdvancesTime = true, int maxRequestsPerMinute = 120, string projectUrl = Project)
    {
        Client = new AdoHttpClient(new HttpClient(Handler), projectUrl, Pat, maxRequestsPerMinute,
            (t, _) => { Delays.Add(t); if (delayAdvancesTime) Time.Advance(t); return Task.CompletedTask; }, Time);
    }
}
