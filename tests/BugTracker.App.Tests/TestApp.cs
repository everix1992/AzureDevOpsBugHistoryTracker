using BugTracker.Ado;
using BugTracker.App.Scanning;
using BugTracker.App.Security;
using BugTracker.Core.Model;
using BugTracker.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BugTracker.App.Tests;

/// <summary>The real host on a test server: temp data directory, in-memory PAT store, the scanner fixture's fake Azure
/// DevOps behind a scriptable factory, its fake clock, and no timer-driven scans.</summary>
public sealed class TestApp : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bugtracker-app-" + Guid.NewGuid().ToString("N"));
    private readonly WebApplication _app;
    private readonly TaskCompletionSource<ScanRun> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private TestApp(ScannerFixture fixture, ScriptedClientFactory factory, bool runScheduler,
        Action<IServiceCollection>? services)
    {
        Fixture = fixture;
        Factory = factory;
        Credentials = new InMemoryCredentialStore();
        _app = AppHost.Build(new AppOptions
        {
            DataDirectory = _dir,
            RunScheduler = runScheduler,
            CredentialStore = Credentials,
            AdoClientFactory = factory,
            TimeProvider = fixture.Time,
            Configure = b =>
            {
                b.WebHost.UseTestServer();
                services?.Invoke(b.Services);
            },
        });
        Coordinator.ScanFinished += run => _finished.TrySetResult(run);
    }

    /// <summary>The app is configured and scripted before it starts, because a scheduler loop runs a cycle as soon as it
    /// can.</summary>
    public static async Task<TestApp> CreateAsync(bool configured = false, bool runScheduler = false,
        Action<TestApp>? beforeStart = null, Action<IServiceCollection>? services = null)
    {
        var fixture = await ScannerFixture.CreateAsync();
        var app = new TestApp(fixture, new ScriptedClientFactory(fixture.Factory), runScheduler, services);
        if (configured) await app.ConfigureAsync();
        beforeStart?.Invoke(app);
        await app._app.StartAsync();
        app.Client = app.Create(withHeader: true);
        return app;
    }

    public ScannerFixture Fixture { get; }
    public ScriptedClientFactory Factory { get; }
    public InMemoryCredentialStore Credentials { get; }
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => _app.Services;
    public TrackerStore Store => Services.GetRequiredService<TrackerStore>();
    public ScanCoordinator Coordinator => Services.GetRequiredService<ScanCoordinator>();
    public Scanner Scanner => Services.GetRequiredService<Scanner>();

    /// <summary>Completes with the first run finished after the app started.</summary>
    public Task<ScanRun> FirstFinishedScan => _finished.Task;

    public HttpClient Create(bool withHeader)
    {
        var client = _app.GetTestClient();
        if (withHeader) client.DefaultRequestHeaders.Add("X-BugTracker", "1");
        return client;
    }

    public async Task ConfigureAsync()
    {
        await Store.SaveSettingsAsync(Fixture.Settings);
        Credentials.WritePat("test-pat");
        await Store.UpsertPeopleAsync([(ScannerFixture.DevA, "Developer A"), (ScannerFixture.DevB, "Developer B")]);
    }

    public async Task<IReadOnlyList<ScanRun>> WaitForRunsAsync(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var runs = await Store.GetRecentScanRunsAsync(100);
            if (runs.Count >= count) return runs;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Expected {count} scan runs, found {runs.Count}.");
            await Task.Delay(20);
        }
    }

    public Task ScheduleBackfillAsync(DateOnly from, DateOnly until)
        => Coordinator.RunExclusiveAsync(async _ =>
        {
            await Scanner.ScheduleBackfillAsync(from, until);
            return true;
        }, default);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        Fixture.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}

/// <summary>Wraps a factory so a test can hold, fail or observe the queries a scan makes.</summary>
public sealed class ScriptedClientFactory(IAdoClientFactory inner) : IAdoClientFactory
{
    /// <summary>Awaited at the start of every changed-since query (a regular scan).</summary>
    public Func<Task>? BeforeRegularQuery { get; set; }

    /// <summary>Awaited at the start of every created-between query (a backfill month).</summary>
    public Func<Task>? BeforeBackfillQuery { get; set; }

    public Exception? BackfillFailure { get; set; }

    public IAdoClient Create() => new Client(inner.Create(), this);

    public IAdoClient Create(string projectUrl, string pat, int maxRequestsPerMinute)
        => new Client(inner.Create(projectUrl, pat, maxRequestsPerMinute), this);

    private sealed class Client(IAdoClient fake, ScriptedClientFactory owner) : IAdoClient
    {
        public int ThrottleWaits => fake.ThrottleWaits;

        public async Task<IReadOnlyList<int>> FindChangedSinceAsync(IReadOnlyCollection<string> types, DateOnly since,
            CancellationToken ct)
        {
            if (owner.BeforeRegularQuery is { } before) await before();
            return await fake.FindChangedSinceAsync(types, since, ct);
        }

        public async Task<IReadOnlyList<int>> FindCreatedBetweenAsync(IReadOnlyCollection<string> types,
            DateOnly fromInclusive, DateOnly toExclusive, CancellationToken ct)
        {
            if (owner.BeforeBackfillQuery is { } before) await before();
            if (owner.BackfillFailure is { } failure) throw failure;
            return await fake.FindCreatedBetweenAsync(types, fromInclusive, toExclusive, ct);
        }

        public Task<IReadOnlyList<AdoWorkItem>> GetWorkItemsAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
            => fake.GetWorkItemsAsync(ids, ct);

        public Task<IReadOnlyList<AdoRevision>> GetRevisionsAsync(int id, CancellationToken ct)
            => fake.GetRevisionsAsync(id, ct);

        public Task<IReadOnlyList<IterationNode>> GetIterationsAsync(CancellationToken ct) => fake.GetIterationsAsync(ct);

        public Task<IReadOnlyList<string>> GetStatesAsync(string workItemType, CancellationToken ct)
            => fake.GetStatesAsync(workItemType, ct);
    }
}
