namespace BugTracker.App;

public static class AppPaths
{
    public const string DataDirectoryVariable = "BUGTRACKER_DATA_DIR";

    /// <summary>The <c>BUGTRACKER_DATA_DIR</c> variable when set, otherwise %LOCALAPPDATA%\AzureDevOpsBugHistoryTracker.</summary>
    public static string DefaultDataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(DataDirectoryVariable);
            return !string.IsNullOrWhiteSpace(overridden)
                ? overridden
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AzureDevOpsBugHistoryTracker");
        }
    }

    public static string DatabasePath(string dataDirectory) => Path.Combine(dataDirectory, "bugtracker.db");
}
