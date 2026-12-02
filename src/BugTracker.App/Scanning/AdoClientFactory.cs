using BugTracker.Ado;
using BugTracker.App.Security;
using BugTracker.Data;

namespace BugTracker.App.Scanning;

public sealed class AdoClientFactory(TrackerStore store, ICredentialStore credentials, IHttpClientFactory http)
    : IAdoClientFactory
{
    /// <summary>The named client registered with a primary handler that does not follow redirects.</summary>
    public const string HttpClientName = "AzureDevOps";

    public IAdoClient Create()
    {
        var pat = credentials.ReadPat();
        if (string.IsNullOrEmpty(pat)) throw new AdoAuthenticationException("No personal access token is stored.");
        var settings = store.GetSettingsAsync().GetAwaiter().GetResult();
        return Create(settings.ProjectUrl, pat, settings.MaxRequestsPerMinute);
    }

    public IAdoClient Create(string projectUrl, string pat, int maxRequestsPerMinute)
        => new AdoHttpClient(http.CreateClient(HttpClientName), projectUrl, pat, maxRequestsPerMinute);
}
