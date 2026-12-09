using System.Runtime.InteropServices;
using Markt.Core;

namespace Markt.App;

/// <summary>
/// The notification-area icon. Its colour shows the state (grey idle, yellow needs you, green syncing, red problem), a left click
/// opens the window and a right click shows a small menu. It needs no extra package: the icon is drawn in code and the menu is the
/// standard Windows one. Messages arrive on a hidden message-only window on the UI thread.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;
    private const uint WM_APP_TRAY = 0x8001;                       // WM_APP + 1: what the icon sends us
    private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    private const uint MF_STRING = 0x0, MF_GRAYED = 0x1, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100;
    private const int CmdOpen = 1, CmdToggleSync = 3, CmdIdentify = 4, CmdExit = 9;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hWnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO icon);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[]? bits);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    private readonly Func<string?> _mediaText;
    private readonly Func<bool> _syncPaused;
    private readonly Func<bool> _hasPendingQuestion;
    private readonly Dictionary<TrayState, IntPtr> _icons = new();
    private readonly SubclassProc _proc;                        // kept in a field so it is not collected while Windows can call it
    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");   // sent when Explorer restarts
    private TrayState _state = TrayState.Gray;
    private string _tip = "Markt";
    private bool _added;

    public event Action? OpenRequested;
    public event Action? ToggleSyncRequested;
    public event Action? IdentifyRequested;
    public event Action? ExitRequested;

    public TrayIcon(Func<string?> mediaText, Func<bool> syncPaused, Func<bool> hasPendingQuestion)
    {
        _mediaText = mediaText;
        _syncPaused = syncPaused;
        _hasPendingQuestion = hasPendingQuestion;
        _proc = Proc;

        _hwnd = CreateWindowEx(0, "STATIC", "Markt tray", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        SetWindowSubclass(_hwnd, _proc, (UIntPtr)1, UIntPtr.Zero);

        _icons[TrayState.Gray] = MakeIcon(140, 150, 155, dot: false);
        _icons[TrayState.Yellow] = MakeIcon(241, 196, 15);
        _icons[TrayState.Green] = MakeIcon(46, 204, 113);
        _icons[TrayState.Red] = MakeIcon(231, 76, 60);
        Notify(NIM_ADD);
        _added = true;
    }

    /// <summary>Changes the colour and the hover text (Windows allows 127 characters).</summary>
    public void Update(TrayState state, string tip)
    {
        _state = state;
        _tip = tip.Length > 120 ? tip[..120] : tip;
        if (_added) Notify(NIM_MODIFY);
    }

    private void Notify(uint message)
    {
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_APP_TRAY,
            hIcon = _icons[_state],
            szTip = _tip,
            szInfo = "",
            szInfoTitle = "",
        };
        Shell_NotifyIcon(message, ref data);
    }

    private IntPtr Proc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WM_APP_TRAY)
        {
            var mouse = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouse == WM_LBUTTONUP) OpenRequested?.Invoke();
            else if (mouse == WM_RBUTTONUP) ShowMenu();
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _added)
        {
            Notify(NIM_ADD);                                    // Explorer restarted: put the icon back
            return IntPtr.Zero;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, (UIntPtr)CmdOpen, "Open Markt");
        AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenu(menu, MF_STRING | MF_GRAYED, (UIntPtr)2, _mediaText() ?? "Nothing is playing");
        // lit up while a video waits to be identified (the icon is yellow then); grey otherwise
        AppendMenu(menu, _hasPendingQuestion() ? MF_STRING : MF_STRING | MF_GRAYED, (UIntPtr)CmdIdentify, "Identify this video...");
        AppendMenu(menu, MF_STRING, (UIntPtr)CmdToggleSync, _syncPaused() ? "Resume synchronization" : "Pause synchronization");
        AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenu(menu, MF_STRING, (UIntPtr)CmdExit, "Exit Markt");

        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd);                             // required, or the menu would not close when you click elsewhere
        var command = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_RETURNCMD, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);        // WM_NULL: lets the menu finish cleanly
        DestroyMenu(menu);

        switch (command)
        {
            case CmdOpen: OpenRequested?.Invoke(); break;
            case CmdToggleSync: ToggleSyncRequested?.Invoke(); break;
            case CmdIdentify: IdentifyRequested?.Invoke(); break;
            case CmdExit: ExitRequested?.Invoke(); break;
        }
    }

    /// <summary>The Markt symbol (the "tray icon" picture, black) as 32x32 pixels, R, G, B, A each.</summary>
    private const string Symbol = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAEAAAAAAAAAKQAAAJAAAADWAAAA9QAAAPgAAADfAAAAnwAAADkAAAAAAAAAAAAAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAAAABAAAAAQAAAAEAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAABAAAAAAAAAH0AAADxAAAA/wAAAP8AAAD/AAAA/wAAAP8AAAD/AAAA+gAAAJcAAAALAAAAAAAAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAABAAAAAgAAAAUAAACtAAAA/wAAAP8AAAD7AAAA/QAAAP4AAAD+AAAA/QAAAPsAAAD9AAAA/wAAAMgAAAATAAAAAAAAAAIAAAAAAAAAAAAAAAMAAAAAAAAAIgAAAHYAAACZAAAAgQAAAC8AAAAAAAAAAgAAAAAAAAAAAAAAAQAAAAMAAAAAAAAArQAAAP8AAAD1AAAA+QAAAPsAAAD9AAAA/gAAAP4AAAD+AAAA/gAAAP4AAAD5AAAA/wAAAMsAAAAQAAAAAAAAAAIAAAADAAAAAAAAAGkAAADyAAAA/wAAAP8AAAD/AAAA/AAAAHIAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAI4AAAD/AAAA/wAAAP8AAAD/AAAA/wAAAP8AAAD7AAAA/gAAAP4AAAD+AAAA/gAAAP4AAAD6AAAA/wAAAMMAAAAJAAAAAgAAAAAAAAB9AAAA/wAAAP8AAAD6AAAA+gAAAPkAAAD+AAAA/wAAAEgAAAAAAAAABAAAAAAAAABeAAAA/wAAAP0AAADRAAAApwAAAJ8AAADAAAAA+AAAAP8AAAD7AAAA/gAAAP4AAAD+AAAA/gAAAP4AAAD6AAAA/wAAALkAAAAHAAAAcwAAAP8AAAD6AAAA/QAAAP4AAAD+AAAA/gAAAPsAAAD+AAAAtwAAAAMAAAAAAAAALQAAAP8AAACpAAAANgAAAAEAAAAAAAAAAAAAAAAAAAAoAAAArAAAAP8AAAD7AAAA/gAAAP4AAAD+AAAA/gAAAP0AAAD9AAAA/wAAAKUAAAD9AAAA/AAAAP0AAAD+AAAA/gAAAP4AAAD8AAAA+gAAAPwAAADdAAAAAgAAAAsAAADQAAAAaAAAAAAAAAAAAAAAAAAAAAMAAAAEAAAAAgAAAAAAAAAAAAAAjwAAAP8AAAD6AAAA/gAAAP4AAAD9AAAA/gAAAPkAAAC/AAAA9wAAAP4AAAD9AAAA/gAAAP4AAAD+AAAA+wAAAP8AAAD/AAAA/wAAAPUAAAAAAAAAfwAAAFcAAAAAAAAABAAAAAIAAAAAAAAAAAAAAAAAAAABAAAAAQAAAAUAAAAdAAAAuAAAAP8AAAD7AAAA/gAAAP4AAAD8AAAAwwAAAOsAAAD/AAAA/QAAAP4AAAD+AAAA/gAAAPoAAAD/AAAA2AAAAGEAAABKAAAA1AAAADoAAABoAAAAAAAAAAUAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAAAAAAAIAAAAZwAAABgAAAASAAAA6gAAAPwAAAD9AAAA/AAAAMMAAADoAAAA/wAAAP0AAAD+AAAA/gAAAP4AAAD6AAAA/wAAAK8AAAAOAAAAAAAAAAAAAAB9AAAAeQAAAA0AAAACAAAAAQAAAAAAAAAAAAAAAAAAAAMAAAAAAAAADwAAAIgAAAAsAAAAAAAAAAAAAABHAAAA/wAAAPsAAADDAAAA5gAAAP8AAAD8AAAA/gAAAP4AAAD+AAAA+QAAAP8AAACoAAAAAQAAAAAAAAAHAAAAAgAAAKAAAABxAAAAAAAAAAIAAAAAAAAAAAAAAAAAAAAFAAAAAAAAAB0AAACiAAAAMwAAAAAAAAADAAAADQAAADQAAAB7AAAA0QAAAOcAAAD/AAAA/QAAAP4AAAD+AAAA/gAAAPkAAAD/AAAArQAAAAIAAAACAAAACAAAAAAAAABWAAAAqQAAAHoAAAAAAAAABwAAAAMAAAAEAAAAAAAAAAAAAAA8AAAAswAAADAAAAAAAAAABwAAAAAAAAB2AAAAeQAAAHAAAAD4AAAA/wAAAP0AAAD+AAAA/gAAAP4AAAD6AAAA/wAAAK8AAAAGAAAABQAAAAUAAAAAAAAAKwAAANkAAAAoAAAAsQAAACEAAAAAAAAAAAAAAAAAAAAMAAAAfAAAALEAAAAgAAAAAAAAAAMAAAADAAAAAAAAAKoAAAD/AAAA/wAAAP8AAAD9AAAA/gAAAP4AAAD8AAAA+wAAAP8AAACWAAAAAAAAAAAAAAAAAAAAAAAAAFIAAADXAAAARQAAAAAAAABDAAAAwAAAAHoAAABkAAAAhAAAAK4AAAB6AAAAAQAAAAAAAAACAAAAAAAAAAQAAAAAAAAAeAAAAP8AAAD1AAAA/QAAAP4AAAD9AAAA+wAAAP8AAAD/AAAAmwAAADkAAAA9AAAARgAAAGQAAACYAAAAngAAACQAAAAAAAAAAwAAAAAAAAAYAAAAYgAAAGsAAABNAAAAEAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAQAAAAEAAAAPAAAA0AAAAP8AAAD/AAAA/wAAAP8AAAD/AAAA4gAAAFUAAAAAAAAAOAAAAFoAAABgAAAATwAAACEAAAAAAAAAAAAAAAMAAAAAAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAZAAAApwAAAO4AAAD3AAAA2QAAAIgAAAAYAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAMAAAACAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";

    /// <summary>The black symbol; a coloured dot in the corner shows the state (no dot while the state is gray).</summary>
    private static IntPtr MakeIcon(byte red, byte green, byte blue, bool dot = true)
    {
        const int size = 32;
        var symbol = Convert.FromBase64String(Symbol);
        var pixels = new byte[size * size * 4];                 // B, G, R, A
        for (var i = 0; i < size * size; i++)
        {
            pixels[i * 4] = symbol[i * 4 + 2];
            pixels[i * 4 + 1] = symbol[i * 4 + 1];
            pixels[i * 4 + 2] = symbol[i * 4];
            pixels[i * 4 + 3] = symbol[i * 4 + 3];
        }
        if (dot)
        {
            const double cx = 25.5, cy = 25.5, radius = 5;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var inside = 0;
                    for (var sy = 0; sy < 4; sy++)
                        for (var sx = 0; sx < 4; sx++)
                        {
                            var dx = x + (sx + 0.5) / 4 - cx;
                            var dy = y + (sy + 0.5) / 4 - cy;
                            if (dx * dx + dy * dy <= radius * radius) inside++;
                        }
                    if (inside == 0) continue;
                    var o = (y * size + x) * 4;
                    var cover = inside / 16.0;
                    var below = pixels[o + 3] / 255.0;
                    var alpha = cover + below * (1 - cover);
                    pixels[o] = (byte)((blue * cover + pixels[o] * below * (1 - cover)) / alpha);
                    pixels[o + 1] = (byte)((green * cover + pixels[o + 1] * below * (1 - cover)) / alpha);
                    pixels[o + 2] = (byte)((red * cover + pixels[o + 2] * below * (1 - cover)) / alpha);
                    pixels[o + 3] = (byte)(alpha * 255);
                }
            }
        }

        var colour = CreateBitmap(size, size, 1, 32, pixels);
        var mask = CreateBitmap(size, size, 1, 1, new byte[size * 4]);
        var info = new ICONINFO { fIcon = true, hbmColor = colour, hbmMask = mask };
        var icon = CreateIconIndirect(ref info);
        DeleteObject(colour);
        DeleteObject(mask);
        return icon;
    }

    public void Dispose()
    {
        if (_added) Notify(NIM_DELETE);
        _added = false;
        RemoveWindowSubclass(_hwnd, _proc, (UIntPtr)1);
        DestroyWindow(_hwnd);
        foreach (var icon in _icons.Values) DestroyIcon(icon);
        _icons.Clear();
    }
}
