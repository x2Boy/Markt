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

    /// <summary>The registry list, plus (when PotPlayer keeps its settings in an .ini) that file's list, plus PotPlayer's saved playlist.</summary>
    public static IReadOnlyList<RememberedEntry> ReadAll()
    {
        var list = new List<RememberedEntry>(ReadRegistry());
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (var dir in new[] { "PotPlayerMini64", "PotPlayerMini" })
            {
                var root = Path.Combine(appData, dir);
                if (!Directory.Exists(root)) continue;
                foreach (var ini in Directory.EnumerateFiles(root, "*.ini")) list.AddRange(ParseIni(SafeLines(ini)));
                var pl = Path.Combine(root, "Playlist");
                if (Directory.Exists(pl))
                    foreach (var dpl in Directory.EnumerateFiles(pl, "*.dpl")) list.AddRange(ParsePlaylist(SafeLines(dpl)));
            }
        }
        catch (Exception) { /* best effort: the registry list alone is what we had before */ }
        return list;
    }

    private static string[] SafeLines(string path)
    {
        try { return File.ReadAllLines(path); } catch (Exception) { return Array.Empty<string>(); }
    }

    /// <summary>The [RememberFiles] section of PotPlayer's .ini: lines "slot=positionMs=path".</summary>
    public static IReadOnlyList<RememberedEntry> ParseIni(IEnumerable<string> lines)
    {
        var list = new List<RememberedEntry>();
        var inside = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { inside = line.Equals("[RememberFiles]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inside) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            if (RememberedEntry.Parse(line[..eq], line[(eq + 1)..]) is { } e) list.Add(e);
        }
        return list;
    }

    /// <summary>PotPlayer's saved playlist (.dpl): lines "N*file*address". Lowest priority: no position, slot = line number.</summary>
    public static IReadOnlyList<RememberedEntry> ParsePlaylist(IEnumerable<string> lines)
    {
        var list = new List<RememberedEntry>();
        foreach (var raw in lines)
        {
            var parts = raw.Trim().Split('*', 3);
            if (parts.Length != 3 || !parts[1].Equals("file", StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) continue;
            var path = parts[2].Trim();
            if (path.Contains("://", StringComparison.Ordinal) || (path.Length > 2 && char.IsLetter(path[0]) && path[1] == ':'))
                list.Add(new RememberedEntry(n, 0, path));
        }
        return list;
    }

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
            .Select(g => g.OrderByDescending(e => e.Slot).First())
            .OrderByDescending(e => e.Slot)            // the most recently remembered first (the best guess when several match)
            .Select(e => e.FullPath)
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
