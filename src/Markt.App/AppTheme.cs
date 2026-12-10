using Microsoft.UI.Xaml;

namespace Markt.App;

/// <summary>
/// The colour theme the person chose (follow Windows, light or dark). Every Markt window registers here; choosing another theme changes
/// them all at once. "Follow Windows" is simply no override.
/// </summary>
internal static class AppTheme
{
    private static readonly List<WeakReference<Window>> Windows = new();

    public static ElementTheme Requested { get; private set; } = ElementTheme.Default;

    public static string ToSetting(int index) => index switch { 1 => "light", 2 => "dark", _ => "system" };

    public static int ToIndex(string? setting) => setting switch { "light" => 1, "dark" => 2, _ => 0 };

    /// <summary>Puts a window under the chosen theme (call after InitializeComponent).</summary>
    public static void Register(Window window)
    {
        Windows.Add(new WeakReference<Window>(window));
        Apply(window);
    }

    /// <summary>Switches every window to the saved choice ("system", "light" or "dark").</summary>
    public static void Set(string? setting)
    {
        Requested = setting switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Windows.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var reference in Windows.ToList())
            if (reference.TryGetTarget(out var window)) Apply(window);
    }

    private static void Apply(Window window)
    {
        try { if (window.Content is FrameworkElement root) root.RequestedTheme = Requested; }
        catch (Exception) { /* the window is closing */ }
    }
}
