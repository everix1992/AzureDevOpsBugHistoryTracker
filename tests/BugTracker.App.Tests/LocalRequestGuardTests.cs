using System.Net;
using BugTracker.App.Scanning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace BugTracker.App.Tests;

public sealed class LocalRequestGuardTests
{
    private static async Task<HttpResponseMessage> SendAsync(TestApp app, HttpMethod method, string path,
        string? host = null, bool header = true)
    {
        using var client = app.Create(withHeader: header);
        using var request = new HttpRequestMessage(method, path);
        if (host is not null) request.Headers.Host = host;
        return await client.SendAsync(request);
    }

    private static void AssertForbidsFraming(HttpResponseMessage response)
        => Assert.Contains("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));

    [Fact]
    public async Task Guard_RejectsForeignHost()
    {
        await using var app = await TestApp.CreateAsync();
        using var response = await SendAsync(app, HttpMethod.Get, "/api/status", "evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        AssertForbidsFraming(response);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1:5088")]
    public async Task Guard_AllowsLocalhostAndLoopback(string host)
    {
        await using var app = await TestApp.CreateAsync();
        using var response = await SendAsync(app, HttpMethod.Get, "/api/status", host);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Guard_RejectsPostWithoutHeader()
    {
        await using var app = await TestApp.CreateAsync();
        using var response = await SendAsync(app, HttpMethod.Post, "/api/scan", header: false);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("HEAD", null)]
    [InlineData("OPTIONS", null)]
    [InlineData("PUT", null)]
    [InlineData("DELETE", null)]
    [InlineData("POST", "0")]
    [InlineData("POST", "true")]
    public async Task Guard_RejectsNonGetWithoutExactHeader(string method, string? value)
    {
        await using var app = await TestApp.CreateAsync();
        using var client = app.Create(withHeader: false);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/scan");
        if (value is not null) request.Headers.Add("X-BugTracker", value);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Guard_AllowsGetWithoutHeader()
    {
        await using var app = await TestApp.CreateAsync();
        using var response = await SendAsync(app, HttpMethod.Get, "/api/status", header: false);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/status")]
    [InlineData("/")]
    public async Task Responses_ForbidFraming(string path)
    {
        await using var app = await TestApp.CreateAsync();
        using var response = await app.Client.GetAsync(path);
        AssertForbidsFraming(response);
    }

    [Fact]
    public async Task AdoHttpClient_DoesNotFollowRedirects()
    {
        await using var app = await TestApp.CreateAsync();
        var options = app.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(AdoClientFactory.HttpClientName);
        var builder = app.Services.GetRequiredService<HttpMessageHandlerBuilder>();
        foreach (var action in options.HttpMessageHandlerBuilderActions) action(builder);

        var handler = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);
        Assert.False(handler.AllowAutoRedirect);
    }
}
