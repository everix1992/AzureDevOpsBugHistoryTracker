using Meziantou.Framework.Win32;

namespace BugTracker.App.Security;

public sealed class WindowsCredentialStore(string targetName = "AzureDevOpsBugHistoryTracker:PAT") : ICredentialStore
{
    private const string UserName = "pat";

    public string? ReadPat() => CredentialManager.ReadCredential(targetName)?.Password;

    public void WritePat(string pat)
        => CredentialManager.WriteCredential(targetName, UserName, pat, CredentialPersistence.LocalMachine);

    public void DeletePat()
    {
        if (CredentialManager.ReadCredential(targetName) is not null) CredentialManager.DeleteCredential(targetName);
    }
}
