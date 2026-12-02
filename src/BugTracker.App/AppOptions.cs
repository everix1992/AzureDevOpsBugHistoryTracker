using BugTracker.App.Scanning;
using BugTracker.App.Security;
using Microsoft.AspNetCore.Builder;

namespace BugTracker.App;

public sealed class AppOptions
{
    public string DataDirectory { get; init; } = AppPaths.DefaultDataDirectory;
    public bool Demo { get; init; }

    /// <summary>False for <c>--demo-fresh</c>: the demo host starts with no settings, so the wizard runs.</summary>
    public bool DemoPrefill { get; init; } = true;

    /// <summary>False disables only the timer-driven cycles; <see cref="ScanCoordinator.TryRequestScan"/> still scans.</summary>
    public bool RunScheduler { get; init; } = true;

    public ICredentialStore? CredentialStore { get; init; }
    public IAdoClientFactory? AdoClientFactory { get; init; }
    public TimeProvider? TimeProvider { get; init; }
    public Action<WebApplicationBuilder>? Configure { get; init; }
}
