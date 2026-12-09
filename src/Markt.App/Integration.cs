using System.Runtime.InteropServices;

namespace Markt.App;

/// <summary>Finds MarktLauncher.exe: installed it sits next to Markt; in development it is in the launcher project's build folder.</summary>
internal static class LauncherLocator
{
    public const string FileName = "MarktLauncher.exe";

    public static string? Find()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, FileName);
        if (File.Exists(beside)) return beside;

        // development layout: walk up to the folder that has src\Markt.Launcher\bin and take the newest build in it
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var build = Path.Combine(dir.FullName, "src", "Markt.Launcher", "bin");
            if (!Directory.Exists(build)) continue;
            return Directory.EnumerateFiles(build, FileName, SearchOption.AllDirectories)
                            .OrderByDescending(File.GetLastWriteTimeUtc)
                            .FirstOrDefault();
        }
        return null;
    }
}

internal static class ShortcutMaker
{
    /// <summary>Creates a .lnk file (through Windows Script Host, which every Windows has).</summary>
    public static void Create(string shortcutPath, string target, string iconPath)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(shortcutPath);
        link.TargetPath = target;
        link.WorkingDirectory = Path.GetDirectoryName(target) ?? "";
        link.IconLocation = iconPath + ",0";
        link.Description = "PotPlayer with Markt";
        link.Save();
    }
}

internal static class ShellNotify
{
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>Tells Explorer that file associations changed, so "Open with" and the file icons refresh now (SHCNE_ASSOCCHANGED).</summary>
    public static void AssociationsChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
}
