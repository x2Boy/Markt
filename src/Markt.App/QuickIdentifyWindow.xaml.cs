using System.Numerics;
using Markt.App.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Markt.App;

/// <summary>
/// The corner popup that asks "which video is this?" so the Markt window does not have to cover the screen. It appears without
/// taking focus (the video keeps playing and keeps focus); the person clicks into it to search and answer.
/// </summary>
public sealed partial class QuickIdentifyWindow : Window
{
    private readonly DispatcherQueueTimer _fade;
    private IdentifyPanel? _panel;

    public QuickIdentifyWindow()
    {
        InitializeComponent();
        PopupWindow.Prepare(this, neverActivate: false);          // can be clicked and typed into, but is never activated by showing it
        SystemBackdrop = new AlwaysActiveAcrylic();
        AppTheme.Register(this);

        _fade = DispatcherQueue.CreateTimer();
        _fade.IsRepeating = false;
        _fade.Interval = TimeSpan.FromMilliseconds(300);
        _fade.Tick += (_, _) =>
        {
            PopupWindow.Hide(this);
            PanelHost.Content = null;
            _panel = null;
        };
    }

    public void Present(IdentifyPanel panel)
    {
        _fade.Stop();
        _panel?.Cancel();
        _panel = panel;
        PanelHost.Content = panel;

        PopupWindow.ShowBottomRight(this, 440, 580, radiusDip: 14);

        Card.Opacity = 0;
        Card.Translation = new Vector3(0, 14, 0);
        DispatcherQueue.TryEnqueue(() =>
        {
            Card.Opacity = 1;
            Card.Translation = Vector3.Zero;
        });
    }

    /// <summary>Fades the popup out and hides it.</summary>
    public void Dismiss()
    {
        _panel?.Cancel();
        Card.Opacity = 0;
        Card.Translation = new Vector3(0, 14, 0);
        _fade.Start();
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape) _panel?.RaiseNotNow();
    }
}
