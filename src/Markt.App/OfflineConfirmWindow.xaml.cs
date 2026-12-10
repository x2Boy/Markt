using System.Numerics;
using Markt.App.Controls;
using Markt.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Markt.App;

/// <summary>
/// "Confirm what you watched offline": one window, centred on the screen, with one card for every video that was watched without a
/// connection. It appears without taking focus (the video keeps playing), stays until every card is answered, and disappears by itself
/// then. "Ask me later" closes it and keeps the notes for the next time.
/// </summary>
public sealed partial class OfflineConfirmWindow : Window
{
    private readonly DispatcherQueueTimer _fade;
    private readonly Dictionary<OfflineWatch, (OfflineCard Card, Action Cancel)> _cards = new();
    private bool _visible;

    public OfflineConfirmWindow()
    {
        InitializeComponent();
        PopupWindow.Prepare(this, neverActivate: false);          // clickable, but never activated by showing it
        SystemBackdrop = new AlwaysActiveAcrylic();
        AppTheme.Register(this);

        _fade = DispatcherQueue.CreateTimer();
        _fade.IsRepeating = false;
        _fade.Interval = TimeSpan.FromMilliseconds(300);
        _fade.Tick += (_, _) =>
        {
            PopupWindow.Hide(this);
            _visible = false;
        };
    }

    /// <summary>Adds the card for a video and shows the window if it is not showing.</summary>
    private OfflineCard AddCard(OfflineWatch watch, Action cancel)
    {
        if (_cards.TryGetValue(watch, out var old))
        {
            CardsPanel.Children.Remove(old.Card);
            _cards.Remove(watch);
        }
        var card = new OfflineCard(watch.FileName, watch.EndedAt.ToLocalTime().ToString("f"));
        _cards[watch] = (card, cancel);
        CardsPanel.Children.Add(card);
        Present();
        return card;
    }

    public void ShowConfirm(OfflineWatch watch, string title, string? subtitle, string? posterFile, Action<bool> answer, Action cancel) =>
        AddCard(watch, cancel).ShowConfirm(title, subtitle, posterFile, answer);

    public void ShowQuestion(OfflineWatch watch, IdentifyPanel panel, Action cancel) =>
        AddCard(watch, cancel).ShowQuestion(panel);

    /// <summary>Takes the card away (it was answered); the window fades out when the last one is gone.</summary>
    public void Remove(OfflineWatch watch)
    {
        if (!_cards.Remove(watch, out var gone)) return;
        CardsPanel.Children.Remove(gone.Card);
        if (_cards.Count == 0) Dismiss();
    }

    /// <summary>Cancels every open question (the notes stay) and closes the window.</summary>
    public void CancelAll()
    {
        var open = _cards.Values.ToList();
        _cards.Clear();
        CardsPanel.Children.Clear();
        Dismiss();
        foreach (var (_, cancel) in open) cancel();
    }

    private void Present()
    {
        _fade.Stop();
        if (_visible) return;
        _visible = true;

        Card.Opacity = 0;
        PopupWindow.ShowBottomRight(this, 560, 720, radiusDip: 14);   // sizes it (never larger than the screen) and rounds it

        // ... then the middle of the screen: the corner is where the other notifications appear.
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new Windows.Graphics.PointInt32(work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2));

        Card.Translation = new Vector3(0, 14, 0);
        DispatcherQueue.TryEnqueue(() =>
        {
            Card.Opacity = 1;
            Card.Translation = Vector3.Zero;
        });
    }

    private void Dismiss()
    {
        Card.Opacity = 0;
        Card.Translation = new Vector3(0, 14, 0);
        _fade.Start();
    }

    private void Later_Click(object sender, RoutedEventArgs e) => CancelAll();

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape) CancelAll();
    }
}
