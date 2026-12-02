using System.Diagnostics;
using BugTracker.App.Scanning;
using BugTracker.Core.Model;
using BugTracker.Data;

namespace BugTracker.App.Tray;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _lastScan;
    private readonly ScanCoordinator _coordinator;
    private readonly SynchronizationContext _ui;
    private readonly string _dashboardUrl;

    public TrayApplicationContext(ScanCoordinator coordinator, TrackerStore store, int port)
    {
        _coordinator = coordinator;
        _dashboardUrl = $"http://127.0.0.1:{port}/";

        _lastScan = new ToolStripMenuItem(LastScanText(null)) { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open dashboard", null, (_, _) => OpenDashboard());
        menu.Items.Add("Scan now", null, (_, _) => _coordinator.TryRequestScan());
        menu.Items.Add(_lastScan);
        menu.Items.Add("Exit", null, (_, _) => Application.ExitThread());

        // Creating the menu installs the Windows Forms context, which every background update is posted through.
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("No UI synchronization context.");
        _icon = new NotifyIcon
        {
            Icon = TrayIcons.Normal,
            Text = "Azure DevOps Bug History Tracker",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenDashboard();

        _coordinator.ScanFinished += OnScanFinished;
        _ = Task.Run(async () => (await store.GetRecentScanRunsAsync(1)).FirstOrDefault())
            .ContinueWith(t => { if (t.IsCompletedSuccessfully) _ui.Post(_ => Show(t.Result), null); }, TaskScheduler.Default);
    }

    public static string LastScanText(ScanRun? run, TimeZoneInfo? zone = null)
    {
        if (run is null) return "No scan yet";
        var when = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(run.FinishedUtc ?? run.StartedUtc, DateTimeKind.Utc),
            zone ?? TimeZoneInfo.Local);
        var outcome = run.Result == ScanResult.AuthFailed ? "PAT invalid or expired" : run.Result.ToString();
        return $"Last scan {when:g}: {outcome}";
    }

    public static bool IsFailure(ScanRun? run) => run is { Result: ScanResult.Failed or ScanResult.AuthFailed };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _coordinator.ScanFinished -= OnScanFinished;
            _icon.Visible = false;
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnScanFinished(ScanRun run) => _ui.Post(_ => Show(run), null);

    private void Show(ScanRun? run)
    {
        _lastScan.Text = LastScanText(run);
        _icon.Icon = IsFailure(run) ? TrayIcons.Failed : TrayIcons.Normal;
    }

    private void OpenDashboard()
        => Process.Start(new ProcessStartInfo(_dashboardUrl) { UseShellExecute = true });
}
