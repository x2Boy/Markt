using System.Runtime.InteropServices;
using System.Text;

namespace Markt.PotPlayer;

internal static class NativeMethods
{
    public delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(nint hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(nint hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint hWnd);

    // SendMessageTimeout so a busy/frozen PotPlayer can never hang the companion.
    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint SendMessageTimeout(nint hWnd, uint msg, nint wParam, nint lParam,
        uint flags, uint timeoutMs, out nint result);
    public const uint SMTO_ABORTIFHUNG = 0x0002;
}
