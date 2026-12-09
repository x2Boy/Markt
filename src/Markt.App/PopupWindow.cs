using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Markt.App;

/// <summary>
/// What the corner popups (the notification and the quick "which video?" search) have in common: a borderless, always-on-top
/// window with rounded corners, placed in the bottom-right corner of the work area, and shown WITHOUT taking focus.
/// The notification also refuses activation completely (it is only to be read); the search popup can be clicked and typed into.
/// </summary>
internal static class PopupWindow
{
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const long WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_DLGFRAME = 0x00400000, WS_BORDER = 0x00800000;
    private const long WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOACTIVATE = 0x0010, SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_FRAMECHANGED = 0x0020;
    private const uint SPI_GETWORKAREA = 0x0030;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT rect, uint winIni);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr region, bool redraw);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    /// <summary>Makes the window borderless, topmost, without a taskbar button; optionally one that can never be activated.</summary>
    public static void Prepare(Window window, bool neverActivate)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);

        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        window.AppWindow.SetPresenter(presenter);
        window.AppWindow.IsShownInSwitchers = false;                 // no taskbar button, not in Alt+Tab

        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
        if (neverActivate) style |= WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    /// <summary>
    /// Sizes and places the window in the bottom-right corner (above the taskbar), rounds its corners, and shows it without
    /// activating it. Sizes are in device-independent pixels. A shorter work area (small screens) makes the window shorter.
    /// </summary>
    public static void ShowBottomRight(Window window, double widthDip, double heightDip, double radiusDip)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var scale = GetDpiForWindow(hwnd) / 96.0;

        var area = new RECT();
        SystemParametersInfo(SPI_GETWORKAREA, 0, ref area, 0);
        var margin = (int)(16 * scale);
        var width = (int)Math.Min(widthDip * scale, area.Right - area.Left - 2 * margin);
        var height = (int)Math.Min(heightDip * scale, area.Bottom - area.Top - 2 * margin);

        SetWindowPos(hwnd, HWND_TOPMOST, area.Right - width - margin, area.Bottom - height - margin, width, height, SWP_NOACTIVATE);

        // 1. Remove the frame for real. A window can still carry caption/thick-frame style bits even after the presenter was
        //    told to drop them, and while they are set Windows strokes its 1px window line in the NON-CLIENT band. No region
        //    can hide that line, because the region is clipped to the window, not to the content - which is exactly why the
        //    earlier attempts changed nothing. SWP_FRAMECHANGED makes Windows recompute the frame after the style change.
        var styleBefore = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(styleBefore & ~(WS_CAPTION | WS_THICKFRAME | WS_DLGFRAME | WS_BORDER)));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        // 2. Cut the rounded shape over the CLIENT area, not over the window rectangle. If any frame band is left, the
        //    window line lives in that band and is no longer part of the window at all. With no frame the two are identical.
        GetWindowRect(hwnd, out var windowRect);
        GetClientRect(hwnd, out var clientRect);
        var origin = new POINT();
        ClientToScreen(hwnd, ref origin);
        var offsetX = origin.X - windowRect.Left;
        var offsetY = origin.Y - windowRect.Top;

        var diameter = (int)(radiusDip * 2 * scale);
        SetWindowRgn(hwnd,
            CreateRoundRectRgn(offsetX, offsetY, offsetX + clientRect.Right, offsetY + clientRect.Bottom, diameter, diameter),
            true);                                                   // the system owns the region now

        // 3. One owner of the shape: the region above. Asking DWM to round the window as well made DWM stroke a border along
        //    ITS radius (8 px) which the region then chopped at the corners - the white lines with corner gaps.
        NoRound(hwnd);
        NoBorder(hwnd);

        ShowWindow(hwnd, SW_SHOWNOACTIVATE);

        // DWM re-reads the frame when a window is first shown, which can bring the border back on the next show.
        NoBorder(hwnd);
    }

    /// <summary>DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND.</summary>
    private static void NoRound(IntPtr hwnd)
    {
        var noRound = 1;
        DwmSetWindowAttribute(hwnd, 33, ref noRound, sizeof(int));
    }

    /// <summary>DWMWA_BORDER_COLOR = DWMWA_COLOR_NONE: no thin system outline around the popup.</summary>
    private static void NoBorder(IntPtr hwnd)
    {
        var noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(int));
    }

    public static void Hide(Window window) => ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(window), SW_HIDE);
}