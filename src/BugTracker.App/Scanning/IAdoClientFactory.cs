using BugTracker.Ado;

namespace BugTracker.App.Scanning;

public interface IAdoClientFactory
{
    /// <summary>A new client; its request pacing and <see cref="IAdoClient.ThrottleWaits"/> cover only the
    /// requests made through it.</summary>
    /// <exception cref="AdoAuthenticationException">No PAT is stored.</exception>
    IAdoClient Create();
}
