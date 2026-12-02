namespace BugTracker.App.Security;

public interface ICredentialStore
{
    /// <returns>Null when no PAT is stored.</returns>
    string? ReadPat();
    void WritePat(string pat);
    void DeletePat();
}
