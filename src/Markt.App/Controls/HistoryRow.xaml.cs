using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Markt.App.Controls;

public sealed partial class HistoryRow : UserControl
{
    private bool _hasPoster;

    /// <summary>Raised when the poster is clicked (only once a poster has loaded).</summary>
    public event Action? PosterClicked;

    /// <summary>Raised when "Mark as watched" is pressed.</summary>
    public event Action? MarkWatchedClicked;

    /// <summary>Raised when "Play" is pressed.</summary>
    public event Action? PlayClicked;

    public HistoryRow() => InitializeComponent();

    private void PlayButton_Click(object sender, RoutedEventArgs e) => PlayClicked?.Invoke();

    /// <summary>The Play button is shown for every item; it is greyed out (with the reason) when Markt does not know where the item was played from.</summary>
    public void SetPlayable(bool known)
    {
        PlayButton.IsEnabled = true;     // never greyed out: when the address is not known the click explains why
        ToolTipService.SetToolTip(PlayButton, known
            ? "Open it in PotPlayer again. PotPlayer carries on from where you left it."
            : "Markt has not saved where this was played from. Click for details.");
    }

    private void WatchedButton_Click(object sender, RoutedEventArgs e) => MarkWatchedClicked?.Invoke();

    /// <summary>The button: "Mark as watched", or "✓ Watched" (pressing it again takes the watch off Trakt); both are pressable except while Trakt is being asked.</summary>
    public void SetWatched(bool watched, bool busy = false, string busyText = "Please wait...")
    {
        WatchedButton.Content = busy ? busyText : watched ? "✓ Watched" : "Mark as watched";
        WatchedButton.IsEnabled = !busy;
        ToolTipService.SetToolTip(WatchedButton, watched ? "Marked as watched. Press to mark it as not watched again." : "Record this as watched on Trakt.");
    }

    private void Poster_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_hasPoster) PosterRing.Opacity = 1;
    }

    private void Poster_PointerExited(object sender, PointerRoutedEventArgs e) => PosterRing.Opacity = 0;

    private void Poster_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (!_hasPoster) return;
        e.Handled = true;
        PosterClicked?.Invoke();
    }

    public void Fill(string title, string? subtitle, string detail, string status)
    {
        TitleView.Text = title;
        SubtitleView.Text = subtitle ?? "";
        SubtitleView.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        DetailView.Text = detail;
        StatusView.Text = status;
    }

    /// <summary>The poster fades in when it has been downloaded (or found in the saved pictures).</summary>
    public void SetPoster(BitmapImage picture)
    {
        _hasPoster = true;
        PosterView.Source = picture;
        PosterView.Opacity = 1;
    }
}
