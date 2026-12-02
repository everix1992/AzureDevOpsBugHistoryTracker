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
    private bool _recomputePending;
    private TaskCompletionSource _wake = NewWake();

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
        if (options.RunScheduler) Wake();
        else _ = Task.Run(RunRequestedAsync);
        return true;
    }

    /// <summary>Re-runs attribution once no scan or backfill step is running, without waiting for it. Requests made
    /// while one is still waiting for its turn share that run.</summary>
    public void RequestRecompute()
    {
        lock (_lock)
        {
            if (_recomputePending) return;
            _recomputePending = true;
        }
        _ = Task.Run(RunRecomputeAsync);
    }

    /// <summary>Makes the scheduler loop run a cycle now instead of waiting for its next due time.</summary>
    public void Wake()
    {
        lock (_lock) _wake.TrySetResult();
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
            var interval = Interval(await store.GetSettingsAsync());
            if (time.GetUtcNow() - cycleStarted >= interval) break;

            // The pending and cancelled checks sit inside the gate so a cancel queued behind the previous step lands first.
            var run = await RunStepAsync(async c =>
            {
                var state = await store.GetScanStateAsync();
                return state.BackfillNextMonth is null || state.BackfillCancelled
                    ? null
                    : await scanner.RunBackfillMonthAsync(c);
            }, ct);
            if (run is null) break;
            Raise(run);
            if (run.Result != ScanResult.Succeeded) break;
        }
    }

    private static TimeSpan Interval(TrackerSettings settings)
        => TimeSpan.FromMinutes(Math.Clamp(settings.ScanIntervalMinutes, 1, 1440));

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task ResetWake()
    {
        lock (_lock)
        {
            if (_wake.Task.IsCompleted) _wake = NewWake();
            return _wake.Task;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.RunScheduler) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wake = ResetWake();
            var cycleStarted = time.GetUtcNow();
            var wait = NotConfiguredPoll;
            try
            {
                await RunOnceAsync(stoppingToken);
                var settings = await store.GetSettingsAsync();
                if (IsConfigured(settings, credentials)) wait = cycleStarted + Interval(settings) - time.GetUtcNow();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogError(e, "Scan cycle failed");
            }
            finally
            {
                lock (_lock) _requestPending = false;
            }

            using var stopDelay = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            await Task.WhenAny(Task.Delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, time, stopDelay.Token), wake);
            stopDelay.Cancel();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _shutdown.Cancel();
        await base.StopAsync(cancellationToken);
        // A background recompute does not stop part-way through a write, so shutdown waits for whatever holds the gate.
        try
        {
            await _gate.WaitAsync(cancellationToken);
            _gate.Release();
        }
        catch (OperationCanceledException)
        {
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

    private async Task RunRecomputeAsync()
    {
        try
        {
            await RunExclusiveAsync(async c =>
            {
                // Cleared before the recompute reads anything, so a change saved while it runs asks for another one.
                lock (_lock) _recomputePending = false;
                await scanner.RecomputeAsync(c);
                return true;
            }, _shutdown.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            log.LogError(e, "Recompute failed");
        }
        finally
        {
            lock (_lock) _recomputePending = false;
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
