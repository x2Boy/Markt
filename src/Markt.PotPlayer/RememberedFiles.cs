using System.Globalization;
using Microsoft.Win32;

namespace Markt.PotPlayer;

/// <summary>One slot of PotPlayer's "remember position" list: value "positionMs=fullPath".</summary>
public sealed record RememberedEntry(int Slot, long PositionMs, string FullPath)
{
    /// <summary>True for online streams (the "path" is a URL).</summary>
    public bool IsStream => FullPath.Contains("://", StringComparison.Ordinal);

    /// <summary>Returns null for malformed values and non-numeric slot names. Local paths and stream URLs are kept.</summary>
    public static RememberedEntry? Parse(string slotName, string raw)
    {
        if (!int.TryParse(slotName, NumberStyles.None, CultureInfo.InvariantCulture, out var slot)) return null;
        var eq = raw.IndexOf('=');
        if (eq <= 0) return null;
        if (!long.TryParse(raw[..eq], NumberStyles.None, CultureInfo.InvariantCulture, out var pos)) return null;
        var path = raw[(eq + 1)..];
        return IsLocalPath(path) || path.Contains("://", StringComparison.Ordinal)
            ? new RememberedEntry(slot, pos, path)
            : null;
    }

    // Drive-letter or UNC paths.
    private static bool IsLocalPath(string p) =>
        p.Length > 2 && ((char.IsLetter(p[0]) && p[1] == ':') || p.StartsWith(@"\\", StringComparison.Ordinal));
}

/// <summary>Finds a playing file's full path from PotPlayer's own remembered-files list (read-only, local).</summary>
public static class RememberedFiles
{
    private static readonly string[] KeyPaths =
    {
        @"Software\Daum\PotPlayerMini64\RememberFiles",
        @"Software\Daum\PotPlayerMini\RememberFiles",
    };

    public static IReadOnlyList<RememberedEntry> ReadRegistry()
    {
        var list = new List<RememberedEntry>();
        foreach (var keyPath in KeyPaths)
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is string raw && RememberedEntry.Parse(name, raw) is { } e)
                    list.Add(e);
            }
        }
        return list;
    }

    /// <summary>
    /// All distinct paths whose file name equals the one in the window title. Existing files win:
    /// if at least one exists only those are returned. More than one result means "ambiguous".
    /// </summary>
    public static IReadOnlyList<string> Candidates(
        IEnumerable<RememberedEntry> entries, string? windowTitle, Func<string, bool>? exists = null)
    {
        var wanted = PotPlayerTitle.Strip(windowTitle);
        if (wanted.Length == 0) return Array.Empty<string>();
        exists ??= File.Exists;

        // Stream URLs differ only by their query token, so they are de-duplicated without the query part.
        var matches = entries
            .Where(e => string.Equals(NameOf(e), wanted, StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => KeyOf(e), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => e.Slot).First().FullPath)
            .ToList();

        var existing = matches.Where(exists).ToList();
        return existing.Count > 0 ? existing : matches;
    }

    private static string NameOf(RememberedEntry e)
    {
        if (!e.IsStream) return Path.GetFileName(e.FullPath);
        if (!Uri.TryCreate(e.FullPath, UriKind.Absolute, out var u)) return "";
        var last = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last is null ? "" : Uri.UnescapeDataString(last);
    }

    private static string KeyOf(RememberedEntry e)
    {
        if (!e.IsStream) return e.FullPath;
        var q = e.FullPath.IndexOf('?');
        return q >= 0 ? e.FullPath[..q] : e.FullPath;
    }
}
