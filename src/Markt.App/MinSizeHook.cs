using System.Runtime.InteropServices;

namespace Markt.App;

/// <summary>
/// WinUI windows have no minimum size, so below a certain width the pages turn into a column of single words.
/// This keeps the window from being dragged smaller than a given size (in device-independent pixels) by answering Windows'
/// "what is the smallest size?" message. The standard way to do it.
/// </summary>
internal sealed class MinSizeHook : IDisposable
{
    private const uint WM_GETMINMAXINFO = 0x0024;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    private readonly IntPtr _hwnd;
    private readonly int _minWidth;
    private readonly int _minHeight;
    private readonly SubclassProc _proc;   // kept in a field so it is not garbage collected while Windows can still call it

    public MinSizeHook(IntPtr hwnd, int minWidthDip, int minHeightDip)
    {
        _hwnd = hwnd;
        _minWidth = minWidthDip;
        _minHeight = minHeightDip;
        _proc = Proc;
        SetWindowSubclass(hwnd, _proc, (UIntPtr)1, UIntPtr.Zero);
    }

    private IntPtr Proc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var scale = GetDpiForWindow(hWnd) / 96.0;
            var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            info.ptMinTrackSize.X = (int)(_minWidth * scale);
            info.ptMinTrackSize.Y = (int)(_minHeight * scale);
            Marshal.StructureToPtr(info, lParam, false);
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose() => RemoveWindowSubclass(_hwnd, _proc, (UIntPtr)1);
}
