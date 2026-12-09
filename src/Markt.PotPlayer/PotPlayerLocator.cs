using System.Diagnostics;
using Microsoft.Win32;

namespace Markt.PotPlayer;

/// <summary>What the locator needs to know about the machine. A fake one makes the search testable.</summary>
public interface IPotPlayerProbe
{
    bool FileExists(string path);

    /// <summary>The program file of a PotPlayer that is running right now, if any.</summary>
    string? RunningProcessPath();

    /// <summary>A text value from the registry ("HKCU" or "HKLM"); the default value when <paramref name="valueName"/> is null.</summary>
    string? RegistryString(string hive, string subKey, string? valueName);

    /// <summary>The Program Files folders, then the per-user programs folder (empty entries are skipped).</summary>
    IReadOnlyList<string> ProgramFolders();
}

/// <summary>
/// Finds PotPlayer's program file without asking the person, in this order: the path they chose, a PotPlayer that is already
/// running, the registry's "App Paths" entry, then the usual install folders. Used by the launcher and the Integration page.
/// </summary>
public static class PotPlayerLocator
{
    public static readonly string[] ProcessNames = { "PotPlayerMini64", "PotPlayerMini" };
    public static readonly string[] FileNames = { "PotPlayerMini64.exe", "PotPlayerMini.exe" };
    private static readonly string[] InstallFolders = { @"DAUM\PotPlayer", @"Daum\PotPlayer", "PotPlayer64", "PotPlayer", @"PotPlayer 64 bit" };

    /// <summary>True while a PotPlayer process exists. Cheap enough to ask every few seconds.</summary>
    public static bool IsRunning()
    {
        foreach (var name in ProcessNames)
        {
            var found = Process.GetProcessesByName(name);
            try { if (found.Length > 0) return true; }
            finally { foreach (var process in found) process.Dispose(); }
        }
        return false;
    }

    /// <summary>The first candidate that exists, or null.</summary>
    public static string? Find(string? savedPath, IPotPlayerProbe? probe = null)
    {
        probe ??= new SystemProbe();
        return Candidates(savedPath, probe).FirstOrDefault(probe.FileExists);
    }

    /// <summary>Every place worth checking, best first, without repeats.</summary>
    public static IEnumerable<string> Candidates(string? savedPath, IPotPlayerProbe probe)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> Raw()
        {
            if (!string.IsNullOrWhiteSpace(savedPath)) yield return savedPath.Trim();
            if (probe.RunningProcessPath() is { } running) yield return running;

            foreach (var file in FileNames)
                foreach (var hive in new[] { "HKCU", "HKLM" })
                    if (probe.RegistryString(hive, $@"Software\Microsoft\Windows\CurrentVersion\App Paths\{file}", null) is { } registered)
                        yield return registered.Trim().Trim('"');

            foreach (var folder in probe.ProgramFolders())
                foreach (var install in InstallFolders)
                    foreach (var file in FileNames)
                        yield return Path.Combine(folder, install, file);
        }

        foreach (var candidate in Raw())
            if (!string.IsNullOrWhiteSpace(candidate) && seen.Add(candidate)) yield return candidate;
    }

    /// <summary>The real machine.</summary>
    private sealed class SystemProbe : IPotPlayerProbe
    {
        public bool FileExists(string path) => File.Exists(path);

        public string? RunningProcessPath()
        {
            foreach (var name in ProcessNames)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try { if (process.MainModule?.FileName is { } path) return path; }
                    catch (Exception) { /* a process we may not look into */ }
                    finally { process.Dispose(); }
                }
            }
            return null;
        }

        public string? RegistryString(string hive, string subKey, string? valueName)
        {
            try
            {
                using var key = (hive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(subKey);
                return key?.GetValue(valueName) as string;
            }
            catch (Exception) { return null; }
        }

        public IReadOnlyList<string> ProgramFolders() => new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        }.Where(f => !string.IsNullOrEmpty(f)).ToList();
    }
}
