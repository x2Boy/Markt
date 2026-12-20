using System.Diagnostics;
using System.Runtime.InteropServices;
using Markt.PotPlayer;

// MarktLauncher
//
//   MarktLauncher.exe [video]    "PotPlayer with Markt": starts PotPlayer with the arguments it was given, makes sure Markt is running
//                                (hidden, in the notification area), and is done. It stays nothing: no service, no loop.
//   MarktLauncher.exe --watch    The background helper of the "automatically when PotPlayer starts" mode (see Watcher.cs).
//   MarktLauncher.exe --probe    One check of the way to Trakt (normal / split handshake / relay), saved for Markt, then it exits.
//                                The helper starts it after Windows starts and every 3 hours. It is a separate, short-lived process so
//                                the helper itself stays as small as before.
//
// Markt closes itself when PotPlayer closes (unless it was set to be always on).

var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Markt");

if (args.Length == 1 && args[0].Equals("--watch", StringComparison.OrdinalIgnoreCase)) return Watcher.Run(dataDir);
if (args.Length == 1 && args[0].Equals("--probe", StringComparison.OrdinalIgnoreCase)) return ProbeRunner.Run();

var potPlayer = PotPlayerLocator.Find(MarktStarter.ReadSetting(dataDir, "app-settings.json", "PotPlayerPath"));
if (potPlayer is null)
{
    Notice.Show("PotPlayer was not found.\n\nOpen Markt, go to Integration and choose where PotPlayer is installed.");
    return 1;
}

var start = new ProcessStartInfo(potPlayer) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(potPlayer) ?? "" };
foreach (var argument in args) start.ArgumentList.Add(argument);
Process.Start(start)?.Dispose();                  // PotPlayer first: that is what the person is waiting for

if (!MarktStarter.IsRunning() && !MarktStarter.TryStart(dataDir))
    Notice.Show("PotPlayer was started, but Markt itself was not found.\n\nStart Markt once from its own folder; after that this shortcut can find it.");
return 0;

internal static class Notice
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    /// <summary>The launcher has no window of its own; when it must say something, a plain message box does.</summary>
    public static void Show(string text) => MessageBoxW(IntPtr.Zero, text, "Markt launcher", 0x40 /* information */);
}
