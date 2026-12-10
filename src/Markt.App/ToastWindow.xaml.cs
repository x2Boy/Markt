using System.Numerics;
using Markt.Core;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Markt.App;

/// <summary>
/// The popup for "identified" and similar messages: a small rounded glass card in the bottom-right corner, shown WITHOUT being
/// activated, so it never takes focus from PotPlayer, even in full screen. It fades/slides in, stays for the time the notification
/// asks for (4 s), fades out, and a click dismisses it. With a poster when one was ready in time, otherwise a status icon.
/// </summary>
public sealed partial class ToastWindow : Window
{
    private readonly DispatcherQueueTimer _stay;
    private readonly DispatcherQueueTimer _fade;

    public ToastWindow()
    {
        InitializeComponent();
        PopupWindow.Prepare(this, neverActivate: true);
        SystemBackdrop = new AlwaysActiveAcrylic();
        AppTheme.Register(this);

        _stay = DispatcherQueue.CreateTimer();
        _stay.IsRepeating = false;
        _stay.Tick += (_, _) => Hide();
        _fade = DispatcherQueue.CreateTimer();
        _fade.IsRepeating = false;
        _fade.Interval = TimeSpan.FromMilliseconds(300);
        _fade.Tick += (_, _) => PopupWindow.Hide(this);
    }

    /// <param name="posterFile">The poster's file if it was ready in time; null shows the status icon instead.</param>
    public void Show(UserNotification n, string? posterFile = null)
    {
        _fade.Stop();

        TitleText.Text = n.Title;
        SubtitleText.Text = n.Subtitle ?? "";
        SubtitleText.Visibility = string.IsNullOrEmpty(n.Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        LinesText.Text = string.Join(Environment.NewLine, n.Lines);
        LinesText.Visibility = n.Lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var hasPoster = posterFile is not null;
        PosterFrame.Visibility = hasPoster ? Visibility.Visible : Visibility.Collapsed;
        IconDisc.Visibility = hasPoster ? Visibility.Collapsed : Visibility.Visible;
        if (posterFile is not null) PosterImage.Source = new BitmapImage(new Uri(posterFile));

        var (glyph, red, green, blue) = n.Kind switch
        {
            NotificationKind.Identified or NotificationKind.Watched => ("\uE73E", (byte)46, (byte)204, (byte)113),       // check, green
            NotificationKind.NotIdentified => ("\uE897", (byte)127, (byte)140, (byte)141),                               // question, grey
            NotificationKind.SyncProblem => ("\uE7BA", (byte)231, (byte)76, (byte)60),                                   // warning, red
            NotificationKind.SignInRequired => ("\uE77B", (byte)241, (byte)196, (byte)15),                               // person, amber
            NotificationKind.Rejected => ("\uE783", (byte)231, (byte)76, (byte)60),                                      // error, red
            _ => ("\uE946", (byte)52, (byte)152, (byte)219),                                                             // info, blue
        };
        IconGlyph.Glyph = glyph;
        IconDisc.Background = new SolidColorBrush(ColorHelper.FromArgb(255, red, green, blue));

        var lines = (string.IsNullOrEmpty(n.Subtitle) ? 0 : 1) + n.Lines.Count;
        var height = Math.Max(hasPoster ? 100 : 76, 28 + 24 + 18 * lines);
        PopupWindow.ShowBottomRight(this, 380, height, radiusDip: 14);

        // fade and slide in (one tick later, so the start position has been applied)
        Card.Opacity = 0;
        Card.Translation = new Vector3(0, 14, 0);
        DispatcherQueue.TryEnqueue(() =>
        {
            Card.Opacity = 1;
            Card.Translation = Vector3.Zero;
        });

        _stay.Stop();
        _stay.Interval = TimeSpan.FromSeconds(Math.Max(2, n.DisplaySeconds));
        _stay.Start();
    }

    public void Hide()
    {
        _stay.Stop();
        Card.Opacity = 0;
        Card.Translation = new Vector3(0, 14, 0);
        _fade.Start();                                           // hide the window once the fade-out has finished
    }

    private void Card_PointerPressed(object sender, PointerRoutedEventArgs e) => Hide();
}
