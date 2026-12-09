using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Markt.PotPlayer;

/// <summary>Finding, checking and starting Markt (hidden, in the notification area).</summary>
internal static class MarktStarter
{
    /// <summary>The running Markt holds a named mutex for as long as it lives.</summary>
    public static bool IsRunning()
    {
        if (!Mutex.TryOpenExisting(InstanceNames.App, out var running)) return false;
        running.Dispose();
        return true;
    }

    /// <summary>Starts "Markt.App.exe --tray". False when Markt cannot be found or would not start.</summary>
    public static bool TryStart(string dataDir)
    {
        var exe = Find(dataDir);
        if (exe is null) return false;
        try
        {
            var start = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
    }

    private static string? Find(string dataDir)
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "Markt.App.exe");          // installed: the two sit together
        if (File.Exists(beside)) return beside;

        var remembered = Path.Combine(dataDir, "app-path.txt");                       // development: Markt writes where it ran from
        if (!File.Exists(remembered)) return null;
        var path = File.ReadAllText(remembered).Trim();
        return File.Exists(path) ? path : null;
    }

    /// <summary>One text value from Markt's settings file (the launcher does not depend on Markt.Core).</summary>
    public static string? ReadSetting(string dataDir, string fileName, string property)
    {
        try
        {
            var file = Path.Combine(dataDir, fileName);
            if (!File.Exists(file)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var item in document.RootElement.EnumerateObject())
                if (item.Name.Equals(property, StringComparison.OrdinalIgnoreCase) && item.Value.ValueKind == JsonValueKind.String)
                    return item.Value.GetString();
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        return null;
    }
}
