using System.Net;
using BugTracker.Ado;
using BugTracker.App.Scanning;
using BugTracker.App.Security;
using BugTracker.Core.Model;
using BugTracker.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BugTracker.App.Tests;

public sealed class ScanCoordinatorTests
{
    private static async Task<TestApp> AppWithThreeBackfillMonthsAsync()
    {
        var app = await TestApp.CreateAsync(configured: true);
        await app.ScheduleBackfillAsync(new DateOnly(2026, 1, 1), app.Fixture.Today);
        return app;
    }

    private static async Task<(int Regular, int Backfill, int FailedBackfill)> CountRunsAsync(TestApp app)
    {
        var runs = await app.Store.GetRecentScanRunsAsync(100);
        return (runs.Count(r => r.Kind == ScanKind.Regular), runs.Count(r => r.Kind == ScanKind.Backfill),
            runs.Count(r => r.Kind == ScanKind.Backfill && r.Result == ScanResult.Failed));
    }

    [Fact]
    public async Task Coordinator_SkipsWhenNotConfigured()
    {
        await using var app = await TestApp.CreateAsync();
        await app.Coordinator.RunOnceAsync(default);
        Assert.Empty(await app.Store.GetRecentScanRunsAsync(10));
    }

    [Fact]
    public async Task Coordinator_RunsBackfillMonthsUntilDone()
    {
        await using var app = await AppWithThreeBackfillMonthsAsync();
        await app.Coordinator.RunOnceAsync(default);

        Assert.Equal((1, 3, 0), await CountRunsAsync(app));
        Assert.Null((await app.Store.GetScanStateAsync()).BackfillNextMonth);
    }

    [Fact]
    public async Task Coordinator_FailedBackfillMonth_IsNotRetriedInTheSameCycle()
    {
        await using var app = await AppWithThreeBackfillMonthsAsync();
        app.Factory.BackfillFailure = new AdoRequestException("boom", HttpStatusCode.InternalServerError);

        await app.Coordinator.RunOnceAsync(default);

        Assert.Equal((1, 1, 1), await CountRunsAsync(app));
        Assert.Equal(new DateOnly(2026, 1, 1), (await app.Store.GetScanStateAsync()).BackfillNextMonth);
    }

    [Fact]
    public async Task Coordinator_YieldsToRegularScanWhenIntervalPasses()
    {
        await using var app = await AppWithThreeBackfillMonthsAsync();
        var interval = TimeSpan.FromMinutes(app.Fixture.Settings.ScanIntervalMinutes);
        app.Factory.BeforeBackfillQuery = () =>
        {
            app.Fixture.Time.Advance(interval + TimeSpan.FromMinutes(1));
            return Task.CompletedTask;
        };

        await app.Coordinator.RunOnceAsync(default);
        Assert.Equal((1, 1, 0), await CountRunsAsync(app));

        app.Factory.BeforeBackfillQuery = null;
        await app.Coordinator.RunOnceAsync(default);
        Assert.Equal((2, 3, 0), await CountRunsAsync(app));
    }

    [Fact]
    public async Task Coordinator_StopsBackfillWhenCancelled()
    {
        await using var app = await AppWithThreeBackfillMonthsAsync();
        Assert.Equal(HttpStatusCode.OK, (await app.Client.PostAsync("/api/backfill/cancel", null)).StatusCode);

        await app.Coordinator.RunOnceAsync(default);
        Assert.Equal((1, 0, 0), await CountRunsAsync(app));

        Assert.Equal(HttpStatusCode.OK, (await app.Client.PostAsync("/api/backfill/resume", null)).StatusCode);
        await app.Coordinator.RunOnceAsync(default);
        Assert.Equal((2, 3, 0), await CountRunsAsync(app));
    }

    [Fact]
    public async Task Coordinator_CancelQueuedBehindRunningScan_StopsTheBackfill()
    {
        await using var app = await AppWithThreeBackfillMonthsAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Factory.BeforeRegularQuery = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        var cycle = app.Coordinator.RunOnceAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var cancel = app.Client.PostAsync("/api/backfill/cancel", null);
        await Task.Delay(300);
        release.SetResult();
        await cycle.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK, (await cancel).StatusCode);

        Assert.Equal((1, 0, 0), await CountRunsAsync(app));
    }

    [Fact]
    public async Task Scheduler_NextRegularScanIsDueAtCycleStartPlusInterval()
    {
        var interval = TimeSpan.FromMinutes(60);
        var longCycle = TimeSpan.FromMinutes(20);
        var calls = 0;
        await using var app = await TestApp.CreateAsync(configured: true, runScheduler: true, beforeStart: a =>
            a.Factory.BeforeRegularQuery = () =>
            {
                if (Interlocked.Increment(ref calls) == 1) a.Fixture.Time.Advance(longCycle);
                return Task.CompletedTask;
            });
        await app.WaitForRunsAsync(1);

        app.Fixture.Time.Advance(interval - longCycle - TimeSpan.FromMinutes(1));
        await Task.Delay(300);
        Assert.Single(await app.Store.GetRecentScanRunsAsync(10));

        app.Fixture.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, (await app.WaitForRunsAsync(2)).Count);
    }

    [Fact]
    public async Task Scheduler_RequestDuringTheWaitStartsACycleImmediately()
    {
        await using var app = await TestApp.CreateAsync(configured: true, runScheduler: true);
        await app.WaitForRunsAsync(1);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!app.Coordinator.TryRequestScan())
        {
            Assert.True(DateTime.UtcNow < deadline, "The coordinator stayed busy.");
            await Task.Delay(20);
        }

        Assert.Equal(2, (await app.WaitForRunsAsync(2)).Count);
    }

    [Fact]
    public async Task Coordinator_SurvivesFailedScan()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        app.Fixture.Factory.CreateFailure = new AdoRequestException("boom", HttpStatusCode.InternalServerError);
        await app.Coordinator.RunOnceAsync(default);
        Assert.Equal(ScanResult.Failed, Assert.Single(await app.Store.GetRecentScanRunsAsync(10)).Result);

        app.Fixture.Factory.CreateFailure = null;
        await app.Coordinator.RunOnceAsync(default);
        Assert.Equal(ScanResult.Succeeded, (await app.Store.GetRecentScanRunsAsync(1)).Single().Result);
    }

    [Fact]
    public async Task RunExclusive_WaitsForRunningScan()
    {
        await using var app = await TestApp.CreateAsync(configured: true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Factory.BeforeRegularQuery = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        Assert.True(app.Coordinator.TryRequestScan());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var started = false;
        var work = app.Coordinator.RunExclusiveAsync(_ =>
        {
            started = true;
            return Task.FromResult(42);
        }, default);
        await Task.Delay(200);
        Assert.False(started);
        Assert.False(work.IsCompleted);

        release.SetResult();
        Assert.Equal(42, await work.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(started);
    }

    [CredentialManagerFact]
    public void WindowsCredentialStore_RoundTrip()
    {
        var store = new WindowsCredentialStore($"AzureDevOpsBugHistoryTracker:Test:{Guid.NewGuid()}");
        try
        {
            Assert.Null(store.ReadPat());
            store.WritePat("secret-value");
            Assert.Equal("secret-value", store.ReadPat());
            store.DeletePat();
            Assert.Null(store.ReadPat());
        }
        finally
        {
            store.DeletePat();
        }
    }

    [Fact]
    public async Task AdoClientFactory_ThrowsAuthWithoutPat()
    {
        using var temp = new TempStore();
        var store = await temp.CreateAsync();
        await store.SaveSettingsAsync(new() { ProjectUrl = "https://dev.azure.com/demo-org/Demo" });
        await using var app = await TestApp.CreateAsync();
        var factory = new AdoClientFactory(store, new InMemoryCredentialStore(),
            app.Services.GetRequiredService<IHttpClientFactory>());

        Assert.Throws<AdoAuthenticationException>(() => factory.Create());
    }

    [Fact]
    public async Task AdoClientFactory_BuildsClientWithPat()
    {
        using var temp = new TempStore();
        var store = await temp.CreateAsync();
        await store.SaveSettingsAsync(new() { ProjectUrl = "https://dev.azure.com/demo-org/Demo" });
        var credentials = new InMemoryCredentialStore();
        credentials.WritePat("test-pat");
        await using var app = await TestApp.CreateAsync();
        var factory = new AdoClientFactory(store, credentials, app.Services.GetRequiredService<IHttpClientFactory>());

        Assert.IsType<AdoHttpClient>(factory.Create());
    }

    private sealed class TempStore : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bugtracker-factory-" + Guid.NewGuid().ToString("N"));

        public async Task<TrackerStore> CreateAsync()
        {
            Directory.CreateDirectory(_dir);
            var options = new DbContextOptionsBuilder<TrackerDbContext>()
                .UseSqlite($"Data Source={Path.Combine(_dir, "f.db")}").Options;
            var store = new TrackerStore(new Factory(options));
            await store.MigrateAsync();
            return store;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(_dir, true);
        }

        private sealed class Factory(DbContextOptions<TrackerDbContext> options) : IDbContextFactory<TrackerDbContext>
        {
            public TrackerDbContext CreateDbContext() => new(options);
        }
    }
}
