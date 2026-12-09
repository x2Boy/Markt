using Markt.PotPlayer;
using Microsoft.Win32;

namespace Markt.Core;

/// <summary>What the icon lookup needs to read about file types. A fake one makes it testable.</summary>
public interface IFileTypeRegistry
{
    /// <summary>The default value of HKEY_CLASSES_ROOT\<paramref name="subKey"/>, or null.</summary>
    string? DefaultValue(string subKey);

    /// <summary>The program id Windows is set to open this extension with ("the default app"), or null.</summary>
    string? UserChoiceProgId(string extension);

    /// <summary>The program ids registered for "Open with" for this extension.</summary>
    IReadOnlyList<string> OpenWithProgIds(string extension);
}

/// <summary>
/// Finds the icon PotPlayer itself uses for a video type, by reading PotPlayer's own registration (never a copy of the picture). That is what
/// keeps Markt's "Open with" icons right when a new PotPlayer version changes its icons.
/// </summary>
public static class PotPlayerIcons
{
    public static string? Find(string extension, string? potPlayerExe, IFileTypeRegistry registry)
    {
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        var bare = ext.TrimStart('.');

        var candidates = new List<string?> { registry.UserChoiceProgId(ext), registry.DefaultValue(ext) };
        candidates.AddRange(registry.OpenWithProgIds(ext));
        candidates.AddRange(PotPlayerLocator.FileNames.Select(file => Path.GetFileNameWithoutExtension(file) + "." + bare));   // PotPlayerMini64.mkv

        foreach (var progId in candidates.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Skip Markt's own program ids: their icon is only a copy, and reading it back would hide any later change in PotPlayer.
            if (progId!.StartsWith(LauncherRegistration.ProgIdPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (registry.DefaultValue($@"{progId}\DefaultIcon") is { } icon && icon.Contains("PotPlayer", StringComparison.OrdinalIgnoreCase))
                return icon.Trim();
        }

        foreach (var file in PotPlayerLocator.FileNames)
            if (registry.DefaultValue($@"Applications\{file}\DefaultIcon") is { Length: > 0 } applicationIcon) return applicationIcon.Trim();

        return potPlayerExe is null ? null : $"\"{potPlayerExe}\",0";           // at least PotPlayer's own program icon
    }
}

/// <summary>The real machine's registry.</summary>
public sealed class SystemFileTypeRegistry : IFileTypeRegistry
{
    public string? DefaultValue(string subKey)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(subKey);
            return key?.GetValue(null) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    public string? UserChoiceProgId(string extension)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{extension}\UserChoice");
            return key?.GetValue("ProgId") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    public IReadOnlyList<string> OpenWithProgIds(string extension)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"{extension}\OpenWithProgids");
            return key?.GetValueNames() ?? Array.Empty<string>();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}
