using Microsoft.Win32;

namespace Markt.Core;

/// <summary>
/// The "start with Windows" entry: one value under the current user's Run key (no administrator rights). Windows lists it under
/// Settings > Apps > Startup, where the person can switch it off at any time.
/// </summary>
public static class StartupEntry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Markt";

    /// <summary>
    /// The command line to register for a mode, or null when nothing should be registered (the launcher mode, or a program file that is
    /// not known). "watch" starts the tiny helper; "always" starts Markt itself, hidden in the notification area.
    /// </summary>
    public static string? CommandFor(string? mode, string? launcherPath, string? appPath) => StartModes.Normalize(mode) switch
    {
        StartModes.Watch when !string.IsNullOrWhiteSpace(launcherPath) => $"\"{launcherPath}\" --watch",
        StartModes.Always when !string.IsNullOrWhiteSpace(appPath) => $"\"{appPath}\" --tray",
        _ => null,
    };

    /// <summary>Registers the command, or removes the entry when it is null.</summary>
    public static void Apply(string? command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (command is null) key.DeleteValue(ValueName, throwOnMissingValue: false);
        else key.SetValue(ValueName, command);
    }

    /// <summary>What is registered now, or null.</summary>
    public static string? Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) as string;
    }
}
