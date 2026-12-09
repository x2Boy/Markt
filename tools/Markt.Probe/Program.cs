using System.Runtime.InteropServices;
using System.Text;
using Markt.PotPlayer;

// Diagnostic probe: prints what PotPlayer reports and every semantic event. Press Ctrl+C to quit.
// Read-only. Nothing is sent anywhere.
Console.WriteLine("Markt probe. Start PotPlayer and play something. Ctrl+C to quit.\n");

Console.WriteLine("Windows whose class name contains 'Pot':");
Native.EnumWindows((h, _) =>
{
    var c = new StringBuilder(128); Native.GetClassName(h, c, c.Capacity);
    if (c.ToString().Contains("Pot", StringComparison.OrdinalIgnoreCase))
    {
        var t = new StringBuilder(256); Native.GetWindowText(h, t, t.Capacity);
        Console.WriteLine($"  class='{c}' title='{t}'");
    }
    return true;
}, 0);
Console.WriteLine();

var client = new PotPlayerClient();
var monitor = new PlaybackMonitor();
string? lastLine = null;
while (true)
{
    var poll = client.Poll();
    var s = poll.Snapshot;
    var line = poll.Status switch
    {
        PollStatus.Closed => "no PotPlayer window (closed, or not started yet)",
        PollStatus.Busy => "window found but NOT ANSWERING (buffering/loading/seeking): treated as still open",
        _ => $"{s!.State,-7} pos={s.Position:hh\\:mm\\:ss} dur={s.Duration:hh\\:mm\\:ss} title='{s.WindowTitle}'",
    };
    if (line != lastLine) { Console.WriteLine($"[{DateTime.Now:T}] {line}"); lastLine = line; }
    if (poll.Status != PollStatus.Busy)
        foreach (var e in monitor.Observe(s, DateTimeOffset.UtcNow))
            Console.WriteLine($"   >> EVENT: {e.GetType().Name}");
    Thread.Sleep(1000);
}

delegate bool EnumProc(nint h, nint l);

static class Native
{
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(nint h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(nint h, StringBuilder sb, int n);
}
