using System.Text;

namespace Markt.PotPlayer;

/// <summary>Read-only access to a running PotPlayer via its WM_USER query messages.</summary>
public sealed class PotPlayerClient : IPotPlayerSource
{
    private nint _hwnd;

    public PollResult Poll()
    {
        if (_hwnd == 0 || !NativeMethods.IsWindow(_hwnd)) _hwnd = FindMainWindow();
        if (_hwnd == 0) return new PollResult(PollStatus.Closed);

        // The window exists but may be too busy to answer (a stream that is buffering, a seek, a file that is loading).
        // That is NOT the same as closed.
        if (!Query(PotPlayerMessages.GetPlayStatus, out var status) ||
            !Query(PotPlayerMessages.GetCurrentTime, out var posMs) ||
            !Query(PotPlayerMessages.GetTotalTime, out var durMs))
            return new PollResult(PollStatus.Busy);

        NativeMethods.GetWindowThreadProcessId(_hwnd, out var pid);
        var state = status switch { 2 => PlayState.Playing, 1 => PlayState.Paused, _ => PlayState.Stopped };
        return new PollResult(PollStatus.Ok, new PlayerSnapshot(_hwnd, (int)pid, state,
            TimeSpan.FromMilliseconds(Math.Max(0, posMs)),
            TimeSpan.FromMilliseconds(Math.Max(0, durMs)),
            GetTitle(_hwnd)));
    }

    private bool Query(nint code, out long value)
    {
        value = 0;
        var r = NativeMethods.SendMessageTimeout(_hwnd, PotPlayerMessages.WM_USER, code, 0,
            NativeMethods.SMTO_ABORTIFHUNG, 250, out var res);
        if (r == 0) return false;
        value = (int)res; // 32-bit signed (-1 = stopped)
        return true;
    }

    private static string? GetTitle(nint h)
    {
        var sb = new StringBuilder(512);
        return NativeMethods.GetWindowText(h, sb, sb.Capacity) > 0 ? sb.ToString() : null;
    }

    private static nint FindMainWindow()
    {
        nint found = 0;
        NativeMethods.EnumWindows((h, _) =>
        {
            var cls = new StringBuilder(64);
            NativeMethods.GetClassName(h, cls, cls.Capacity);
            if (PotPlayerMessages.WindowClasses.Contains(cls.ToString())) { found = h; return false; }
            return true;
        }, 0);
        return found;
    }
}
