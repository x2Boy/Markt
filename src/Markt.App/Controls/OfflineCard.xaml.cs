using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Markt.App.Controls;

/// <summary>One video watched without a connection, as a card in the "watched offline" window. See OfflineCard.xaml.</summary>
public sealed partial class OfflineCard : UserControl
{
    private Action<bool>? _answer;

    public OfflineCard(string fileName, string when)
    {
        InitializeComponent();
        FileText.Text = fileName;
        WhenText.Text = "WATCHED OFFLINE  ·  " + when;
    }

    /// <summary>Markt found a likely match: show it with Confirm / Decline.</summary>
    public void ShowConfirm(string title, string? subtitle, string? posterFile, Action<bool> answer)
    {
        _answer = answer;
        TitleText.Text = title;
        SubtitleText.Text = subtitle ?? "";
        SubtitleText.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        if (posterFile is not null) PosterImage.Source = new BitmapImage(new Uri(posterFile));
        QuestionHost.Visibility = Visibility.Collapsed;
        ConfirmPanel.Visibility = Visibility.Visible;
    }

    /// <summary>Markt could not decide: show the search question (names, results with posters).</summary>
    public void ShowQuestion(IdentifyPanel panel)
    {
        ConfirmPanel.Visibility = Visibility.Collapsed;
        QuestionHost.Content = panel;
        QuestionHost.Visibility = Visibility.Visible;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => Finish(true);
    private void Decline_Click(object sender, RoutedEventArgs e) => Finish(false);

    private void Finish(bool yes)
    {
        var answer = _answer;
        _answer = null;
        answer?.Invoke(yes);
    }
}
