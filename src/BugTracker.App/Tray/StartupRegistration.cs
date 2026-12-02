using Microsoft.Win32;

namespace BugTracker.App.Tray;

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AzureDevOpsBugHistoryTracker";

    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } path) key.SetValue(ValueName, $"\"{path}\"");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
