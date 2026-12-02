using System.Diagnostics;
using BugTracker.App.Scanning;
using BugTracker.App.Tray;
using BugTracker.Data;
using Microsoft.Data.Sqlite;

namespace BugTracker.App;

internal static class Program
{
    private const string MutexName = @"Local\AzureDevOpsBugHistoryTracker";

    [STAThread]
    private static int Main(string[] args)
    {
        var demo = args.Contains("--demo") || args.Contains("--demo-fresh");
        var demoDirectory = demo
            ? Path.Combine(Path.GetTempPath(), "AzureDevOpsBugHistoryTracker-demo-" + Guid.NewGuid().ToString("N"))
            : null;
        var options = new AppOptions
        {
            Demo = demo,
            DemoPrefill = !args.Contains("--demo-fresh"),
            DataDirectory = demoDirectory ?? AppPaths.DefaultDataDirectory,
        };

        using var mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            var port = AppHost.ReadStoredPort(options);
            Process.Start(new ProcessStartInfo($"http://127.0.0.1:{port}/") { UseShellExecute = true });
            return 0;
        }

        ApplicationConfiguration.Initialize();
        WebApplication? app = null;
        try
        {
            app = AppHost.Build(options);
            app.StartAsync().GetAwaiter().GetResult();
            var store = app.Services.GetRequiredService<TrackerStore>();
            var settings = store.GetSettingsAsync().GetAwaiter().GetResult();
            if (!demo) StartupRegistration.Apply(settings.StartWithWindows);

            using var tray = new TrayApplicationContext(app.Services.GetRequiredService<ScanCoordinator>(), store,
                settings.Port);
            Application.Run(tray);
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "Azure DevOps Bug History Tracker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (app is not null)
            {
                app.StopAsync().GetAwaiter().GetResult();
                app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            if (demoDirectory is not null)
            {
                SqliteConnection.ClearAllPools();
                try
                {
                    Directory.Delete(demoDirectory, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
