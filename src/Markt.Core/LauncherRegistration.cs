using Microsoft.Win32;

namespace Markt.Core;

/// <summary>One registry value to write under HKEY_CURRENT_USER. A null value writes an empty "REG_NONE" value, which is how Windows lists a program under "Open with".</summary>
public sealed record RegistryWrite(string Key, string? Name, string? Value);

public sealed record RegistryValueRemoval(string Key, string Name);

public sealed record RegistryRemoval(IReadOnlyList<string> Keys, IReadOnlyList<RegistryValueRemoval> Values);

/// <summary>
/// Makes "PotPlayer (with Markt)" show up in Windows' "Open with" list for video files, without administrator rights (everything is
/// under HKEY_CURRENT_USER), with the SAME file icon PotPlayer uses for each type (read from PotPlayer's own registration, so a new
/// PotPlayer version's icons are picked up the next time Markt syncs). Each video type gets its own program id (<c>Markt.PotPlayer.mkv</c>)
/// because that is what carries a per-type icon. Windows does not let programs make themselves the default for a file type: the person
/// picks it once ("Open with" > "Always"), which is why this only registers and never forces anything.
/// </summary>
public static class LauncherRegistration
{
    public const string ExeName = "MarktLauncher.exe";
    public const string FriendlyName = "PotPlayer (with Markt)";
    public const string ProgIdPrefix = "Markt.PotPlayer.";

    /// <summary>Every video type Markt may ever have registered; used to clean up types that are no longer wanted.</summary>
    public static readonly string[] KnownExtensions =
        { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".webm", ".flv", ".m2ts", ".mts", ".vob", ".ogv", ".3gp" };

    private static string Root => $@"Software\Classes\Applications\{ExeName}";

    public static string ProgIdFor(string extension) => ProgIdPrefix + extension.TrimStart('.');

    /// <summary>Extensions are accepted as ".mkv" or "mkv", in any case, once each; anything that is not a plain extension is dropped.</summary>
    public static IReadOnlyList<string> NormalizeExtensions(IEnumerable<string> extensions) =>
        extensions.Select(e => e.Trim().TrimStart('.').ToLowerInvariant())
                  .Where(e => e.Length is > 0 and <= 10 && e.All(char.IsLetterOrDigit))
                  .Distinct()
                  .Select(e => "." + e)
                  .ToList();

    /// <param name="iconFor">The icon location PotPlayer uses for an extension (for example <c>"C:\...\PotPlayerMini64.exe",-1</c>), or null.</param>
    public static IReadOnlyList<RegistryWrite> Plan(string launcherPath, IEnumerable<string> extensions, Func<string, string?> iconFor)
    {
        var command = $"\"{launcherPath}\" \"%1\"";
        var ownIcon = $"\"{launcherPath}\",0";
        var plan = new List<RegistryWrite>
        {
            new(Root, "FriendlyAppName", FriendlyName),
            new($@"{Root}\shell\open", "FriendlyAppName", FriendlyName),
            new($@"{Root}\shell\open\command", null, command),
            new($@"{Root}\DefaultIcon", null, ownIcon),
        };
        foreach (var ext in NormalizeExtensions(extensions))
        {
            var progId = ProgIdFor(ext);
            var progKey = $@"Software\Classes\{progId}";
            plan.Add(new RegistryWrite($@"{Root}\SupportedTypes", ext, ""));
            plan.Add(new RegistryWrite(progKey, null, $"{ext.TrimStart('.').ToUpperInvariant()} video file"));
            plan.Add(new RegistryWrite($@"{progKey}\DefaultIcon", null, iconFor(ext) ?? ownIcon));
            plan.Add(new RegistryWrite($@"{progKey}\shell\open", "FriendlyAppName", FriendlyName));
            plan.Add(new RegistryWrite($@"{progKey}\shell\open\command", null, command));
            plan.Add(new RegistryWrite($@"Software\Classes\{ext}\OpenWithProgids", progId, null));
        }
        return plan;
    }

    /// <summary>What undoes <see cref="Plan"/> for the given types: the application entry, each program id, and its "Open with" value (plus the entry older versions wrote).</summary>
    public static RegistryRemoval Removal(IEnumerable<string> extensions)
    {
        var exts = NormalizeExtensions(extensions);
        var keys = new List<string> { Root };
        keys.AddRange(exts.Select(e => $@"Software\Classes\{ProgIdFor(e)}"));
        keys.AddRange(exts.Select(e => $@"Software\Classes\{e}\OpenWithList\{ExeName}"));      // written by v0.12 and v0.13
        var values = exts.Select(e => new RegistryValueRemoval($@"Software\Classes\{e}\OpenWithProgids", ProgIdFor(e))).ToList();
        return new RegistryRemoval(keys, values);
    }

    /// <summary>Clean-up for the types that are no longer wanted: everything known, except what <paramref name="wanted"/> keeps. The application entry stays.</summary>
    public static RegistryRemoval RemovalOfUnwanted(IEnumerable<string> wanted)
    {
        var keep = NormalizeExtensions(wanted).ToHashSet();
        var removal = Removal(KnownExtensions.Where(e => !keep.Contains(e)));
        return removal with { Keys = removal.Keys.Where(k => !k.Equals($@"Software\Classes\Applications\{ExeName}", StringComparison.Ordinal)).ToList() };
    }

    /// <summary>Writes what is missing or different. Returns true when anything actually changed (so Windows only needs telling then).</summary>
    public static bool Apply(IEnumerable<RegistryWrite> plan)
    {
        var changed = false;
        foreach (var write in plan)
        {
            using var key = Registry.CurrentUser.CreateSubKey(write.Key);
            var name = write.Name ?? "";
            if (write.Value is null)
            {
                if (key.GetValue(name) is not null && key.GetValueKind(name) == RegistryValueKind.None) continue;
                key.SetValue(name, Array.Empty<byte>(), RegistryValueKind.None);
            }
            else
            {
                if (key.GetValue(name) is string existing && existing == write.Value) continue;
                key.SetValue(name, write.Value);
            }
            changed = true;
        }
        return changed;
    }

    /// <summary>Removes what exists. Returns true when anything was actually removed.</summary>
    public static bool Remove(RegistryRemoval removal)
    {
        var changed = false;
        foreach (var value in removal.Values)
        {
            using var key = Registry.CurrentUser.OpenSubKey(value.Key, writable: true);
            if (key?.GetValue(value.Name) is null) continue;
            key.DeleteValue(value.Name, throwOnMissingValue: false);
            changed = true;
        }
        foreach (var path in removal.Keys)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(path))
                if (key is null) continue;
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            changed = true;
        }
        return changed;
    }

    /// <summary>True when the application entry exists.</summary>
    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{Root}\shell\open\command");
        return key is not null;
    }
}
