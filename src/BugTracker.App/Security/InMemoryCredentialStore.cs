namespace BugTracker.App.Security;

public sealed class InMemoryCredentialStore : ICredentialStore
{
    private readonly object _lock = new();
    private string? _pat;

    public string? ReadPat()
    {
        lock (_lock) return _pat;
    }

    public void WritePat(string pat)
    {
        lock (_lock) _pat = pat;
    }

    public void DeletePat()
    {
        lock (_lock) _pat = null;
    }
}
