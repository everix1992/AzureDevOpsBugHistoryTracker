using System.Text.Json.Serialization;
using BugTracker.Ado;
using BugTracker.App.Api;
using BugTracker.App.Scanning;
using BugTracker.App.Security;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace BugTracker.App;

public static class AppHost
{
    private const int DefaultPort = 5088;

    public static WebApplication Build(AppOptions options)
    {
        var store = OpenStore(options, out var factory);
        var port = ReadPort(store);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var time = options.TimeProvider ?? TimeProvider.System;
        ICredentialStore credentials = options.CredentialStore
            ?? (options.Demo ? new InMemoryCredentialStore() : new WindowsCredentialStore());

        var services = builder.Services;
        services.AddSingleton(options);
        services.AddSingleton(time);
        services.AddSingleton(factory);
        services.AddSingleton(store);
        services.AddSingleton(credentials);
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddHttpClient(AdoClientFactory.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IAdoClientFactory>(sp => options.AdoClientFactory
            ?? (options.Demo
                ? new DemoClientFactory(time)
                : new AdoClientFactory(store, credentials, sp.GetRequiredService<IHttpClientFactory>())));
        services.AddSingleton<Random>(_ => Random.Shared);
        services.AddSingleton<Scanner>();
        if (options is { Demo: true, DemoPrefill: true })
            services.AddHostedService<DemoSeeder>();
        services.AddSingleton<ScanCoordinator>();
        services.AddHostedService(sp => sp.GetRequiredService<ScanCoordinator>());

        options.Configure?.Invoke(builder);
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            await next(context);
        });
        app.UseMiddleware<LocalRequestGuard>();
        app.UseStaticFiles();
        app.MapStatusEndpoints(options.Demo);
        app.MapSettingsEndpoints();
        app.MapPeopleEndpoints();
        app.MapReviewEndpoints();
        app.MapMetricsEndpoints();
        app.MapNotesEndpoints();
        app.MapFallback(ServeIndexAsync);
        return app;
    }

    /// <summary>The port stored in the settings of the data directory, for a second launch that only opens the browser.</summary>
    public static int ReadStoredPort(AppOptions options) => ReadPort(OpenStore(options, out _));

    private static async Task ServeIndexAsync(HttpContext context)
    {
        var index = context.RequestServices.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider
            .GetFileInfo("index.html");
        if (context.Request.Path.StartsWithSegments("/api") || !index.Exists)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = "text/html; charset=utf-8";
        await using var stream = index.CreateReadStream();
        await stream.CopyToAsync(context.Response.Body);
    }

    private static TrackerStore OpenStore(AppOptions options, out IDbContextFactory<TrackerDbContext> factory)
    {
        Directory.CreateDirectory(options.DataDirectory);
        var dbOptions = new DbContextOptionsBuilder<TrackerDbContext>()
            .UseSqlite($"Data Source={AppPaths.DatabasePath(options.DataDirectory)}").Options;
        factory = new DirectFactory(dbOptions);
        var store = new TrackerStore(factory);
        store.MigrateAsync().GetAwaiter().GetResult();
        using var db = factory.CreateDbContext();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        return store;
    }

    private static int ReadPort(TrackerStore store)
    {
        var port = store.GetSettingsAsync().GetAwaiter().GetResult().Port;
        return port is > 0 and < 65536 ? port : DefaultPort;
    }

    private sealed class DirectFactory(DbContextOptions<TrackerDbContext> options) : IDbContextFactory<TrackerDbContext>
    {
        public TrackerDbContext CreateDbContext() => new(options);
    }

    /// <summary>One shared <see cref="FakeAdoClient"/> built from the demo dataset as of today.</summary>
    private sealed class DemoClientFactory(TimeProvider time) : IAdoClientFactory
    {
        private readonly FakeAdoClient _fake = DemoDataset.Build(DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime));

        public IAdoClient Create() => _fake;

        public IAdoClient Create(string projectUrl, string pat, int maxRequestsPerMinute) => _fake;
    }

    /// <summary>Fills a demo host before the server starts listening: settings, PAT, a scan, the whole backfill,
    /// developers and attribution. Registered ahead of the coordinator so it finishes first.</summary>
    private sealed class DemoSeeder(TrackerStore store, ICredentialStore credentials, Scanner scanner, TimeProvider time)
        : IHostedService
    {
        private const string DemoProjectUrl = "https://dev.azure.com/demo-org/Demo";
        private const int DemoTrackingMonths = 8;

        public async Task StartAsync(CancellationToken ct)
        {
            var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
            var states = new Dictionary<string, StateCategory>
            {
                ["New"] = StateCategory.New,
                ["Coding"] = StateCategory.InDevelopment,
                ["Awaiting Test"] = StateCategory.Resolved,
                ["Closed"] = StateCategory.Closed,
                ["Removed"] = StateCategory.Ignored,
            };
            var settings = new TrackerSettings
            {
                ProjectUrl = DemoProjectUrl,
                TrackingStartDate = today.AddMonths(-DemoTrackingMonths),
                States = new() { ["Bug"] = new(states), ["User Story"] = new(states) },
                IterationRootPath = "Demo",
            };
            await store.SaveSettingsAsync(settings);
            credentials.WritePat("demo-pat");

            Succeeded(await scanner.RunRegularAsync(ct));
            await scanner.ScheduleBackfillAsync(settings.TrackingStartDate, today);
            while (await scanner.RunBackfillMonthAsync(ct) is { } run) Succeeded(run);

            var developers = (await store.GetPeopleAsync()).Where(p => p.Key.StartsWith("dev-", StringComparison.Ordinal))
                .ToList();
            for (var i = 0; i < developers.Count; i++)
                await store.SetPersonFlagsAsync(developers[i].Key, isDeveloper: true, isActive: true, isMe: i == 0);
            await scanner.RecomputeAsync(ct);
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        private static void Succeeded(ScanRun run)
        {
            if (run.Result != ScanResult.Succeeded)
                throw new InvalidOperationException($"Demo seeding failed: {run.Error}");
        }
    }
}
