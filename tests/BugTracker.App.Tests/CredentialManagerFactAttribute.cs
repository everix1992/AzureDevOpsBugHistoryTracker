namespace BugTracker.App.Tests;

/// <summary>A test that writes to the real Windows Credential Manager. It runs only when the environment variable
/// <c>BUGTRACKER_TEST_CREDMAN</c> is <c>1</c>, so an ordinary run never touches the machine's credentials.</summary>
public sealed class CredentialManagerFactAttribute : FactAttribute
{
    public const string Variable = "BUGTRACKER_TEST_CREDMAN";

    public CredentialManagerFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
            Skip = $"Writes to Windows Credential Manager; set {Variable}=1 to run it.";
    }
}
