using System.Net;
using System.Text;
using System.Text.Json;

namespace BugTracker.Ado.Tests;

public class AdoHttpClientTests
{
    private static readonly string[] BugAndStory = ["Bug", "User Story"];

    private static HttpResponseMessage WithHeaders(HttpResponseMessage r, params (string, string)[] headers)
    {
        foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
        return r;
    }

    private static HttpResponseMessage States(params (string, string)[] headers) => WithHeaders(StubHandler.States(), headers);

    [Fact]
    public async Task FindChangedSince_PostsWiqlAndReturnsIds()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Fixture("wiql.json"));

        var ids = await rig.Client.FindChangedSinceAsync(BugAndStory, new DateOnly(2026, 3, 1), default);

        Assert.Equal([100, 101, 205], ids);
        var req = Assert.Single(rig.Handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://dev.azure.com/demo-org/Demo/_apis/wit/wiql?api-version=7.1", req.Url);
        using var body = JsonDocument.Parse(req.Body);
        Assert.Equal("SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] IN ('Bug','User Story') AND [System.ChangedDate] >= '2026-03-01'",
            body.RootElement.GetProperty("query").GetString());
        var expectedAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + Rig.Pat));
        Assert.Equal("Basic " + expectedAuth, req.Headers["Authorization"]);
    }

    [Fact]
    public async Task FindCreatedBetween_UsesInclusiveExclusiveRange()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Fixture("wiql.json"));

        await rig.Client.FindCreatedBetweenAsync(["Bug"], new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), default);

        using var body = JsonDocument.Parse(rig.Handler.Requests[0].Body);
        Assert.EndsWith("AND [System.CreatedDate] >= '2026-01-01' AND [System.CreatedDate] < '2026-02-01'",
            body.RootElement.GetProperty("query").GetString());
    }

    [Fact]
    public async Task Find_EscapesQuotesInTypeNames()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Fixture("wiql.json"));

        await rig.Client.FindChangedSinceAsync(["O'Brien"], new DateOnly(2026, 3, 1), default);

        Assert.Contains("IN ('O''Brien')", JsonDocument.Parse(rig.Handler.Requests[0].Body).RootElement.GetProperty("query").GetString());
    }

    [Fact]
    public async Task Find_ThrowsWhenResultIsTruncated()
    {
        var rig = new Rig();
        var items = string.Join(",", Enumerable.Range(1, 20000).Select(i => "{\"id\":" + i + "}"));
        rig.Handler.Enqueue(StubHandler.Json("{\"workItems\":[" + items + "]}"));

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.FindChangedSinceAsync(["Bug"], new DateOnly(2026, 3, 1), default));
        Assert.Contains("result truncated", ex.Message);
    }

    [Fact]
    public async Task GetWorkItems_BatchesBy200_AndSkipsNulls()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Json("{\"value\":[null,{\"id\":1,\"rev\":1,\"fields\":{}}]}"));
        rig.Handler.Enqueue(StubHandler.Json("{\"value\":[]}"));
        rig.Handler.Enqueue(StubHandler.Json("{\"value\":[]}"));

        var items = await rig.Client.GetWorkItemsAsync(Enumerable.Range(1, 450).ToList(), default);

        Assert.Equal(3, rig.Handler.Requests.Count);
        Assert.All(rig.Handler.Requests, r => Assert.Equal("https://dev.azure.com/demo-org/_apis/wit/workitemsbatch?api-version=7.1", r.Url));
        var sizes = rig.Handler.Requests.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("ids").GetArrayLength()).ToArray();
        Assert.Equal([200, 200, 50], sizes);
        using var first = JsonDocument.Parse(rig.Handler.Requests[0].Body);
        Assert.Equal("Relations", first.RootElement.GetProperty("$expand").GetString());
        Assert.Equal("Omit", first.RootElement.GetProperty("errorPolicy").GetString());
        Assert.Equal(1, Assert.Single(items).Id);
    }

    [Fact]
    public async Task GetWorkItems_KeepsOnlyWorkItemRelations()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Fixture("workitemsbatch.json"));

        var items = await rig.Client.GetWorkItemsAsync([100, 101], default);

        Assert.Equal(2, items.Count);
        Assert.Equal(
            [new AdoRelation("System.LinkTypes.Related", 101), new AdoRelation("System.LinkTypes.Hierarchy-Reverse", 50)],
            items[0].Relations);
        Assert.Equal(4, items[0].Rev);
        Assert.Equal("Bug", items[0].Fields["System.WorkItemType"].GetString());
    }

    [Fact]
    public async Task GetRevisions_FollowsPagesUntilShort()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Fixture("revisions-page1.json"));
        rig.Handler.Enqueue(StubHandler.Fixture("revisions-page2.json"));

        var revisions = await rig.Client.GetRevisionsAsync(100, default);

        Assert.Equal(203, revisions.Count);
        Assert.Equal(2, rig.Handler.Requests.Count);
        Assert.Equal("https://dev.azure.com/demo-org/_apis/wit/workItems/100/revisions?$top=200&$skip=0&api-version=7.1", rig.Handler.Requests[0].Url);
        Assert.Equal("https://dev.azure.com/demo-org/_apis/wit/workItems/100/revisions?$top=200&$skip=200&api-version=7.1", rig.Handler.Requests[1].Url);
    }

    private static HttpResponseMessage RevisionPage(int firstRev, int count) =>
        StubHandler.Json("{\"count\":" + count + ",\"value\":[" + string.Join(",", Enumerable.Range(firstRev, count)
            .Select(rev => "{\"id\":100,\"rev\":" + rev + ",\"fields\":{\"System.State\":\"New\"}}")) + "]}");

    [Fact]
    public async Task GetRevisions_FailsWhenAPageRepeats()
    {
        var rig = new Rig();
        rig.Handler.Default = _ => RevisionPage(1, 200);

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetRevisionsAsync(100, default));

        Assert.Contains("did not move on", ex.Message);
        Assert.Equal(2, rig.Handler.Requests.Count);
    }

    [Fact]
    public async Task GetRevisions_FailsPast10000Revisions()
    {
        var rig = new Rig();
        rig.Handler.Default = _ => RevisionPage(rig.Handler.Requests.Count * 200 - 199, 200);

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetRevisionsAsync(100, default));

        Assert.Contains("10,000", ex.Message);
        Assert.Equal(51, rig.Handler.Requests.Count);
    }

    [Fact]
    public async Task GetRevisions_Reads10000Revisions()
    {
        var rig = new Rig();
        rig.Handler.Default = _ => rig.Handler.Requests.Count <= 50
            ? RevisionPage(rig.Handler.Requests.Count * 200 - 199, 200)
            : RevisionPage(1, 0);

        var revisions = await rig.Client.GetRevisionsAsync(100, default);

        Assert.Equal(10_000, revisions.Count);
        Assert.Equal(10_000, revisions[^1].Rev);
    }

    [Fact]
    public async Task GetIterations_FlattensAndNormalises()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Fixture("iterations.json"));

        var nodes = await rig.Client.GetIterationsAsync(default);

        Assert.Equal("https://dev.azure.com/demo-org/Demo/_apis/wit/classificationnodes/iterations?$depth=14&api-version=7.1", rig.Handler.Requests[0].Url);
        Assert.Equal(["Demo", @"Demo\Past", @"Demo\Past\2026-01", @"Demo\2026-03", @"Demo\Backlog"], nodes.Select(n => n.Path));
        var jan = nodes.Single(n => n.Path == @"Demo\Past\2026-01");
        Assert.Equal(10, jan.Id);
        Assert.Equal("2026-01", jan.Name);
        Assert.Equal(new DateOnly(2026, 1, 1), jan.Start);
        Assert.Equal(new DateOnly(2026, 1, 31), jan.Finish);
        Assert.Null(nodes[0].Start);
    }

    [Fact]
    public async Task GetIterations_FailsWhenTreeIsCutShort()
    {
        var node = "{\"id\":99,\"name\":\"deep\",\"path\":\"\\\\Demo\\\\Iteration\\\\deep\",\"hasChildren\":true}";
        for (var i = 0; i < 14; i++) node = "{\"id\":" + i + ",\"name\":\"n" + i + "\",\"path\":\"\\\\Demo\\\\Iteration\",\"hasChildren\":true,\"children\":[" + node + "]}";
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Json(node));

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetIterationsAsync(default));
        Assert.Contains("iteration tree deeper than expected", ex.Message);
    }

    [Fact]
    public async Task GetStates_ReturnsNames()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.States());

        var states = await rig.Client.GetStatesAsync("User Story", default);

        Assert.Equal(["New", "Coding", "Closed"], states);
        Assert.Equal("https://dev.azure.com/demo-org/Demo/_apis/wit/workitemtypes/User%20Story/states?api-version=7.1", rig.Handler.Requests[0].Url);
    }

    [Fact]
    public async Task SignInPage_ThrowsAuthentication()
    {
        var rig = new Rig();
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "signin.html"));
        rig.Handler.Enqueue(new HttpResponseMessage(HttpStatusCode.NonAuthoritativeInformation) { Content = new StringContent(page, Encoding.UTF8, "text/html") });

        await Assert.ThrowsAsync<AdoAuthenticationException>(() => rig.Client.GetStatesAsync("Bug", default));
    }

    [Fact]
    public async Task HtmlWith200_ThrowsAuthentication()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") });

        await Assert.ThrowsAsync<AdoAuthenticationException>(() => rig.Client.GetStatesAsync("Bug", default));
    }

    [Fact]
    public async Task Unauthorized_ThrowsAuthentication()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await Assert.ThrowsAsync<AdoAuthenticationException>(() => rig.Client.GetStatesAsync("Bug", default));
    }

    [Fact]
    public async Task TooManyRequests_WaitsAndRetries()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(WithHeaders(new HttpResponseMessage(HttpStatusCode.TooManyRequests), ("Retry-After", "7")));
        rig.Handler.Enqueue(StubHandler.States());

        var states = await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal(3, states.Count);
        Assert.Equal([TimeSpan.FromSeconds(7)], rig.Delays);
        Assert.Equal(1, rig.Client.ThrottleWaits);
    }

    [Fact]
    public async Task TooManyRequests_DefaultsTo30SecondsAndCapsAt300()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        rig.Handler.Enqueue(WithHeaders(new HttpResponseMessage(HttpStatusCode.TooManyRequests), ("Retry-After", "9999")));
        rig.Handler.Enqueue(StubHandler.States());

        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(300)], rig.Delays);
    }

    [Fact]
    public async Task TooManyRequests_GivesUpAfterFive()
    {
        var rig = new Rig();
        rig.Handler.Default = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetStatesAsync("Bug", default));

        Assert.Equal(HttpStatusCode.TooManyRequests, ex.Status);
        Assert.Equal(6, rig.Handler.Requests.Count);
        Assert.Equal(5, rig.Delays.Count);
    }

    [Fact]
    public async Task Pacing_SpacesRequests()
    {
        var rig = new Rig(delayAdvancesTime: false, maxRequestsPerMinute: 120);
        rig.Handler.Default = _ => StubHandler.States();

        for (var i = 0; i < 3; i++) await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal([TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.5)], rig.Delays);
        Assert.Equal(0, rig.Client.ThrottleWaits);
    }

    [Fact]
    public async Task Pacing_NoDelayWhenEnoughTimePassed()
    {
        var rig = new Rig(delayAdvancesTime: false, maxRequestsPerMinute: 120);
        rig.Handler.Default = _ => StubHandler.States();

        for (var i = 0; i < 3; i++)
        {
            await rig.Client.GetStatesAsync("Bug", default);
            rig.Time.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.Empty(rig.Delays);
    }

    [Fact]
    public async Task NearLimit_PausesUntilReset()
    {
        var rig = new Rig();
        var reset = rig.Time.GetUtcNow().AddSeconds(45).ToUnixTimeSeconds().ToString();
        rig.Handler.Enqueue(States(("X-RateLimit-Limit", "200"), ("X-RateLimit-Remaining", "30"), ("X-RateLimit-Reset", reset)));
        rig.Handler.Enqueue(StubHandler.States());

        await rig.Client.GetStatesAsync("Bug", default);
        Assert.Empty(rig.Delays);
        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal([TimeSpan.FromSeconds(45)], rig.Delays);
        Assert.Equal(1, rig.Client.ThrottleWaits);
    }

    [Fact]
    public async Task NearLimit_NotTriggeredAboveThreshold()
    {
        var rig = new Rig();
        var reset = rig.Time.GetUtcNow().AddSeconds(45).ToUnixTimeSeconds().ToString();
        rig.Handler.Enqueue(States(("X-RateLimit-Limit", "200"), ("X-RateLimit-Remaining", "150"), ("X-RateLimit-Reset", reset)));
        rig.Handler.Enqueue(StubHandler.States());

        await rig.Client.GetStatesAsync("Bug", default);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Empty(rig.Delays);
        Assert.Equal(0, rig.Client.ThrottleWaits);
    }

    [Theory]
    [InlineData("2000", 300.0)]
    [InlineData(null, 30.0)]
    [InlineData("-100", 0.0)]
    public async Task NearLimit_CapsAndDefaults(string? resetOffsetSeconds, double expectedSeconds)
    {
        var rig = new Rig();
        var headers = new List<(string, string)> { ("X-RateLimit-Limit", "200"), ("X-RateLimit-Remaining", "10") };
        if (resetOffsetSeconds is not null)
            headers.Add(("X-RateLimit-Reset", rig.Time.GetUtcNow().AddSeconds(double.Parse(resetOffsetSeconds)).ToUnixTimeSeconds().ToString()));
        rig.Handler.Enqueue(States(headers.ToArray()));
        rig.Handler.Enqueue(StubHandler.States());

        await rig.Client.GetStatesAsync("Bug", default);
        rig.Time.Advance(TimeSpan.Zero);
        await rig.Client.GetStatesAsync("Bug", default);

        if (expectedSeconds == 0)
        {
            Assert.Equal(0, rig.Client.ThrottleWaits);
            Assert.Equal([TimeSpan.FromSeconds(0.5)], rig.Delays);
        }
        else Assert.Equal([TimeSpan.FromSeconds(expectedSeconds)], rig.Delays);
    }

    [Fact]
    public async Task Pacing_AppliesAfterShortRetryAfter()
    {
        var rig = new Rig(maxRequestsPerMinute: 30);
        var sends = new List<DateTimeOffset>();
        var calls = 0;
        rig.Handler.Default = _ =>
        {
            sends.Add(rig.Time.GetUtcNow());
            return ++calls == 1
                ? WithHeaders(new HttpResponseMessage(HttpStatusCode.TooManyRequests), ("Retry-After", "1"))
                : StubHandler.States();
        };

        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal(1, rig.Client.ThrottleWaits);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)], rig.Delays);
        Assert.True(sends[1] - sends[0] >= TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Pacing_AppliesAfterNearLimitPauseShorterThanSpacing()
    {
        var rig = new Rig(maxRequestsPerMinute: 30);
        var sends = new List<DateTimeOffset>();
        var reset = rig.Time.GetUtcNow().AddSeconds(1).ToUnixTimeSeconds().ToString();
        var calls = 0;
        rig.Handler.Default = _ =>
        {
            sends.Add(rig.Time.GetUtcNow());
            return ++calls == 1
                ? States(("X-RateLimit-Limit", "200"), ("X-RateLimit-Remaining", "30"), ("X-RateLimit-Reset", reset))
                : StubHandler.States();
        };

        await rig.Client.GetStatesAsync("Bug", default);
        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal(1, rig.Client.ThrottleWaits);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)], rig.Delays);
        Assert.True(sends[1] - sends[0] >= TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task RateLimitHeaders_GarbageIsIgnored()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(States(("X-RateLimit-Limit", "200"), ("X-RateLimit-Remaining", "abc"), ("X-RateLimit-Reset", "xyz")));
        rig.Handler.Enqueue(StubHandler.States());

        await rig.Client.GetStatesAsync("Bug", default);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Empty(rig.Delays);
    }

    [Fact]
    public async Task ThrottleWaits_CountsRetryAfterAnd429()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(States(("Retry-After", "5")));
        rig.Handler.Enqueue(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        rig.Handler.Enqueue(StubHandler.States());

        await rig.Client.GetStatesAsync("Bug", default);
        await rig.Client.GetStatesAsync("Bug", default);

        Assert.Equal(2, rig.Client.ThrottleWaits);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)], rig.Delays);
    }

    [Fact]
    public async Task ServerError_MessageOmitsPat()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("boom " + Rig.Pat) });

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetStatesAsync("Bug", default));

        Assert.Equal(HttpStatusCode.InternalServerError, ex.Status);
        Assert.DoesNotContain(Rig.Pat, ex.Message);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + Rig.Pat)), ex.Message);
    }

    [Fact]
    public async Task ErrorResponse_IncludesAzureDevOpsMessage()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(StubHandler.Json("{\"message\":\"VS402337: too many results\"}", HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetStatesAsync("Bug", default));

        Assert.Equal(HttpStatusCode.BadRequest, ex.Status);
        Assert.Contains("400", ex.Message);
        Assert.Contains("VS402337: too many results", ex.Message);
    }

    [Fact]
    public async Task ErrorResponse_MessageIsTruncatedAndOmitsPat()
    {
        var rig = new Rig();
        var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + Rig.Pat));
        var message = $"bad token {Rig.Pat} {basic} " + new string('x', 1000);
        rig.Handler.Enqueue(StubHandler.Json(JsonSerializer.Serialize(new { message }), HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetStatesAsync("Bug", default));

        Assert.Contains("bad token", ex.Message);
        Assert.DoesNotContain(Rig.Pat, ex.Message);
        Assert.DoesNotContain(basic, ex.Message);
        Assert.True(ex.Message.Length < 500, ex.Message);
    }

    [Theory]
    [InlineData("http://dev.azure.com/o/p")]
    [InlineData("https://example.test/o/p")]
    [InlineData("https://dev.azure.com.evil.test/o/p")]
    [InlineData("https://dev.azure.com/o")]
    [InlineData("https://dev.azure.com/o/p/Team")]
    [InlineData("https://dev.azure.com/o/p/Team/_backlogs")]
    [InlineData("https://o.visualstudio.com/p/Team")]
    public void Constructor_RejectsDisallowedHosts(string url)
    {
        Assert.Throws<ArgumentException>(() => new AdoHttpClient(new HttpClient(new StubHandler()), url, "pat"));
    }

    [Theory]
    [InlineData("https://dev.azure.com/o/p")]
    [InlineData("https://o.visualstudio.com/p")]
    [InlineData("https://dev.azure.com/o/p/")]
    [InlineData("https://dev.azure.com/o/p/_workitems/edit/1")]
    [InlineData("https://o.visualstudio.com/p/_backlogs/backlog/p%20Team/Stories")]
    public void Constructor_AcceptsAllowedHosts(string url)
    {
        _ = new AdoHttpClient(new HttpClient(new StubHandler()), url, "pat");
    }

    [Fact]
    public void ProjectName_IsLastSegmentDecoded()
    {
        Assert.Equal("My Project", AdoUrl.ProjectName("https://dev.azure.com/o/My%20Project"));
    }

    [Theory]
    [InlineData("https://dev.azure.com/o/Demo/_workitems/edit/1", "Demo")]
    [InlineData("https://dev.azure.com/o/Demo/", "Demo")]
    [InlineData("https://o.visualstudio.com/Demo/_workitems", "Demo")]
    public void ProjectName_IsTheProjectSegment(string url, string project)
    {
        Assert.Equal(project, AdoUrl.ProjectName(url));
    }

    [Fact]
    public async Task PageUrl_RequestsGoToTheProjectAndOrganisation()
    {
        var rig = new Rig(projectUrl: "https://dev.azure.com/demo-org/Demo/_workitems/edit/1");
        rig.Handler.Enqueue(StubHandler.States());
        rig.Handler.Enqueue(StubHandler.Json("{\"value\":[]}"));

        await rig.Client.GetStatesAsync("Bug", default);
        await rig.Client.GetWorkItemsAsync([1], default);

        Assert.Equal("https://dev.azure.com/demo-org/Demo/_apis/wit/workitemtypes/Bug/states?api-version=7.1",
            rig.Handler.Requests[0].Url);
        Assert.Equal("https://dev.azure.com/demo-org/_apis/wit/workitemsbatch?api-version=7.1", rig.Handler.Requests[1].Url);
    }

    [Theory]
    [InlineData("https://dev.azure.com/demo-org/Demo/")]
    [InlineData("https://Dev.Azure.com/Demo-Org/demo")]
    [InlineData("https://dev.azure.com/demo-org/Demo/_workitems/edit/1")]
    public void ProjectKey_IgnoresCaseTrailingSlashAndPages(string url)
    {
        Assert.Equal(AdoUrl.ProjectKey("https://dev.azure.com/demo-org/Demo"), AdoUrl.ProjectKey(url));
    }

    [Theory]
    [InlineData("https://dev.azure.com/demo-org/Other")]
    [InlineData("https://dev.azure.com/other-org/Demo")]
    [InlineData("https://demo-org.visualstudio.com/Demo")]
    public void ProjectKey_DiffersForAnotherProject(string url)
    {
        Assert.NotEqual(AdoUrl.ProjectKey("https://dev.azure.com/demo-org/Demo"), AdoUrl.ProjectKey(url));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://dev.azure.com/o/p/Team")]
    public void ProjectKey_IsNullForADisallowedUrl(string url)
    {
        Assert.Null(AdoUrl.ProjectKey(url));
    }

    [Theory]
    [InlineData("https://Dev.Azure.com/Demo-Org/Demo/", "https://dev.azure.com/Demo-Org/Demo")]
    [InlineData("https://dev.azure.com/demo-org/Demo/_workitems/edit/1", "https://dev.azure.com/demo-org/Demo")]
    [InlineData("https://demo-org.visualstudio.com/Demo/_backlogs", "https://demo-org.visualstudio.com/Demo")]
    [InlineData("https://dev.azure.com/demo-org/My%20Project", "https://dev.azure.com/demo-org/My%20Project")]
    public void Normalize_KeepsOnlySchemeHostOrganisationAndProject(string url, string expected)
    {
        Assert.Equal(expected, AdoUrl.Normalize(url));
    }

    [Fact]
    public async Task Redirect_IsAnErrorAndNotFollowed()
    {
        var rig = new Rig();
        var redirect = new HttpResponseMessage(HttpStatusCode.Found);
        redirect.Headers.Location = new Uri("https://evil.example.test/steal");
        rig.Handler.Enqueue(redirect);

        await Assert.ThrowsAsync<AdoRequestException>(() => rig.Client.GetStatesAsync("Bug", default));

        Assert.Single(rig.Handler.Requests);
    }
}
