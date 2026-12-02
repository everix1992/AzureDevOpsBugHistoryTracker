using BugTracker.App.Security;
using BugTracker.Core.Model;
using BugTracker.Core.Settings;
using BugTracker.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BugTracker.App.Scanning;

/// <summary>Runs scans on a schedule, one backfill month at a time between them. One gate guards every scan, backfill
/// month and <see cref="RunExclusiveAsync{T}"/> call, so nothing that writes overlaps a scan.</summary>
public sealed class ScanCoordinator(Scanner scanner, TrackerStore store, ICredentialStore credentials, TimeProvider time,
    AppOptions options, ILogger<ScanCoordinator> log) : BackgroundService
{
    private static readonly TimeSpan NotConfiguredPoll = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _lock = new();
    private int _stepsRunning;
    private bool _requestPending;

    public event Action<ScanRun>? ScanFinished;

    /// <summary>True while a scan or backfill step runs, or an on-demand scan is waiting for its turn.</summary>
    public bool IsScanning
    {
        get
        {
            lock (_lock) return _stepsRunning > 0 || _requestPending;
        }
    }

    /// <summary>Configured means a project URL, a stored PAT and at least one mapped state.</summary>
    public static bool IsConfigured(TrackerSettings settings, ICredentialStore credentials)
        => settings.ProjectUrl.Length > 0 && settings.States.Count > 0 && !string.IsNullOrEmpty(credentials.ReadPat());

    /// <returns>False when a scan or backfill step is already running or requested.</returns>
    public bool TryRequestScan()
    {
        lock (_lock)
        {
            if (_stepsRunning > 0 || _requestPending) return false;
            _requestPending = true;
        }
        _ = Task.Run(RunRequestedAsync);
        return true;
    }

    /// <summary>Runs <paramref name="work"/> once no scan or backfill step is running, and keeps them out meanwhile.
    /// The only safe way to call the scanner's other write operations.</summary>
    public async Task<T> RunExclusiveAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            return await work(linked.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One regular scan, then backfill months one at a time while one is pending and not cancelled. A month that
    /// does not succeed, or the scan interval passing since the regular scan started, ends the cycle.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (!IsConfigured(await store.GetSettingsAsync(), credentials)) return;

        var cycleStarted = time.GetUtcNow();
        Raise(await RunStepAsync(c => scanner.RunRegularAsync(c), ct));

        while (!ct.IsCancellationRequested)
        {
            var state = await store.GetScanStateAsync();
            if (state.BackfillNextMonth is null || state.BackfillCancelled) break;
            var interval = TimeSpan.FromMinutes((await store.GetSettingsAsync()).ScanIntervalMinutes);
            if (time.GetUtcNow() - cycleStarted >= interval) break;

            var run = await RunStepAsync(c => scanner.RunBackfillMonthAsync(c), ct);
            if (run is null) break;
            Raise(run);
            if (run.Result != ScanResult.Succeeded) break;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.RunScheduler) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = NotConfiguredPoll;
            try
            {
                await RunOnceAsync(stoppingToken);
                var settings = await store.GetSettingsAsync();
                if (IsConfigured(settings, credentials))
                    wait = TimeSpan.FromMinutes(Math.Max(1, settings.ScanIntervalMinutes));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogError(e, "Scan cycle failed");
            }

            try
            {
                await Task.Delay(wait, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public override void Dispose()
    {
        _shutdown.Cancel();
        base.Dispose();
    }

    private async Task<T> RunStepAsync<T>(Func<CancellationToken, Task<T>> step, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        await _gate.WaitAsync(linked.Token);
        lock (_lock) _stepsRunning++;
        try
        {
            return await step(linked.Token);
        }
        finally
        {
            lock (_lock) _stepsRunning--;
            _gate.Release();
        }
    }

    private async Task RunRequestedAsync()
    {
        ScanRun? run = null;
        try
        {
            if (IsConfigured(await store.GetSettingsAsync(), credentials))
                run = await RunStepAsync(c => scanner.RunRegularAsync(c), _shutdown.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            log.LogError(e, "Requested scan failed");
        }
        finally
        {
            lock (_lock) _requestPending = false;
        }
        if (run is not null) Raise(run);
    }

    private void Raise(ScanRun? run)
    {
        if (run is null) return;
        try
        {
            ScanFinished?.Invoke(run);
        }
        catch (Exception e)
        {
            log.LogError(e, "A scan listener failed");
        }
    }
}
