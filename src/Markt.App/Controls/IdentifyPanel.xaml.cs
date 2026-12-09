using Markt.Core;
using Markt.Identification;
using Markt.Identification.Matching;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Markt.App.Controls;

/// <summary>
/// The "which video is this?" question. Typing in the search box searches Trakt a moment after you stop typing, so "inters" shows
/// Interstellar. Every result has its poster. It reports its answer through <see cref="Finished"/> (once) and does nothing else:
/// where it is shown (the corner popup) is somebody else's business.
/// </summary>
public sealed partial class IdentifyPanel : UserControl
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(350);

    private readonly ConfirmationRequest _request;
    private readonly Func<string, int, CancellationToken, Task<string?>>? _posterFor;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<PromptCandidate>>>? _liveSearch;
    private readonly CancellationTokenSource _life = new();   // stops poster downloads and searches when the panel is done
    private readonly List<object> _choices = new();           // what the list shows, in order: a next-episode guess or search results
    private CancellationTokenSource? _typing;
    private bool _done;

    /// <summary>Raised once with the answer: a choice, "not a movie/series", or "not now".</summary>
    public event Action<PromptResult>? Finished;

    public IdentifyPanel(ConfirmationRequest request,
        Func<string, int, CancellationToken, Task<string?>>? posterFor,
        Func<string, CancellationToken, Task<IReadOnlyList<PromptCandidate>>>? liveSearch,
        bool offline = false)
    {
        InitializeComponent();
        _request = request;
        _posterFor = posterFor;
        _liveSearch = liveSearch;

        FileText.Text = request.FileName;
        ReasonText.Text = request.Reason;
        SeasonBox.Value = request.ParsedSeason ?? double.NaN;
        EpisodeBox.Value = request.ParsedEpisode ?? double.NaN;
        ShowSuggestedChoices();

        _offline = offline;
        if (offline)
        {
            // Inside a card of the "watched offline" window: the card already names the file, so only the question is shown, with
            // answers that fit (the video is not playing right now; the person is looking back at something they watched).
            Root.Padding = new Thickness(0);
            HeadingText.Visibility = Visibility.Collapsed;
            FileInfo.Visibility = string.IsNullOrWhiteSpace(request.Reason) ? Visibility.Collapsed : Visibility.Visible;
            FileText.Visibility = Visibility.Collapsed;
            SearchBox.PlaceholderText = "Search Trakt for the name of what you watched";
            UseButton.Content = "Confirm";
            IgnoreButton.Content = "Decline";
            LaterButton.Content = "Ask me later";
        }
    }

    private readonly bool _offline;

    /// <summary>Stops searching and downloading (the panel is going away).</summary>
    public void Cancel()
    {
        _typing?.Cancel();
        _life.Cancel();
    }

    /// <summary>The same as pressing "Not now" (used for the Esc key).</summary>
    public void RaiseNotNow() => Complete(new Cancelled());

    private void Complete(PromptResult result)
    {
        if (_done) return;
        _done = true;
        Cancel();
        Finished?.Invoke(result);
    }

    // ------------------------------------------------------------------ the list
    private void Reset(string? message)
    {
        ResultsList.Items.Clear();
        _choices.Clear();
        UseButton.IsEnabled = false;
        SeasonBox.Visibility = EpisodeBox.Visibility = Visibility.Collapsed;
        NoteText.Text = message ?? "";
        NoteText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowSuggestedChoices()
    {
        Reset(null);
        if (_request.Suggestion is { } guess)
        {
            _choices.Add(guess);
            int? showId = guess.ShowKey.StartsWith("trakt:", StringComparison.Ordinal) && int.TryParse(guess.ShowKey.AsSpan(6), out var sid) ? sid : null;
            ResultsList.Items.Add(Row($"Next episode: {guess.ShowTitle}", $"S{guess.Season:00}E{guess.Episode:00}", "shows", showId));
        }
        foreach (var c in _request.Candidates) AddCandidate(c);
    }

    private void AddCandidate(PromptCandidate c)
    {
        _choices.Add(c);
        var cand = c.Candidate;
        var year = cand.Year is { } y ? $" ({y})" : "";
        var kind = cand.Kind == CandidateKind.Show ? "TV show" : "Movie";
        var confidence = c.Confidence > 0 ? $"  ·  {c.Confidence:0}% match" : "";
        ResultsList.Items.Add(Row(cand.Title + year, kind + confidence, cand.Kind == CandidateKind.Show ? "shows" : "movies", cand.TraktId));
    }

    /// <summary>One choice: its poster (fades in when it arrives), the title and a second line.</summary>
    private UIElement Row(string title, string detail, string type, int? traktId)
    {
        var poster = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, OpacityTransition = new ScalarTransition() };
        var frame = new Border
        {
            Width = 48,
            Height = 72,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x30, 255, 255, 255)),
            Child = poster,
        };
        var texts = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = detail, Opacity = 0.7, FontSize = 12 },
            },
        };
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(frame);
        grid.Children.Add(texts);

        if (_posterFor is not null && traktId is { } id) _ = LoadPosterAsync(poster, type, id);
        return grid;
    }

    private async Task LoadPosterAsync(Image target, string type, int traktId)
    {
        try
        {
            var file = await _posterFor!(type, traktId, _life.Token);
            if (file is null || _life.IsCancellationRequested) return;
            target.Source = new BitmapImage(new Uri(file));
            target.Opacity = 1;
        }
        catch (Exception) { /* no poster is not a problem */ }
    }

    // ------------------------------------------------------------------ search as you type
    private async Task SearchAsync(TimeSpan wait)
    {
        _typing?.Cancel();
        _typing = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var token = _typing.Token;
        var text = SearchBox.Text.Trim();

        if (text.Length == 0) { ShowSuggestedChoices(); return; }       // cleared: back to the suggestions
        if (_liveSearch is null) return;
        if (text.Length < 2) return;

        try
        {
            if (wait > TimeSpan.Zero) await Task.Delay(wait, token);    // let the typing pause first
            NoteText.Text = "Searching...";
            NoteText.Visibility = Visibility.Visible;
            var found = await _liveSearch(text, token);
            if (token.IsCancellationRequested) return;

            Reset(found.Count == 0 ? $"Nothing found for \"{text}\"." : null);
            foreach (var c in found) AddCandidate(c);
        }
        catch (OperationCanceledException) { /* typing went on: a newer search replaces this one */ }
        catch (Exception)
        {
            // a failed search must never take the app down; the person can keep typing or press Search again
            NoteText.Text = "The search failed. Check your connection and try again.";
            NoteText.Visibility = Visibility.Visible;
        }
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => await SearchAsync(TypingPause);
    private async void SearchButton_Click(object sender, RoutedEventArgs e) => await SearchAsync(TimeSpan.Zero);

    private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) await SearchAsync(TimeSpan.Zero);
    }

    // ------------------------------------------------------------------ answers
    private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = ResultsList.SelectedIndex;
        UseButton.IsEnabled = index >= 0;
        var isShow = index >= 0 && index < _choices.Count && _choices[index] is PromptCandidate { Candidate.Kind: CandidateKind.Show };
        SeasonBox.Visibility = EpisodeBox.Visibility = isShow ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResultsList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => Use_Click(sender, e);

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        var index = ResultsList.SelectedIndex;
        if (index < 0 || index >= _choices.Count) return;
        switch (_choices[index])
        {
            case EpisodeRef guessed: Complete(new ChoseSuggestion(guessed)); break;
            case PromptCandidate picked: Complete(new ChoseCandidate(picked.Candidate, ToInt(SeasonBox), ToInt(EpisodeBox))); break;
        }
    }

    private void Ignore_Click(object sender, RoutedEventArgs e) => Complete(_offline ? new Declined() : new IgnoreFile());
    private void Later_Click(object sender, RoutedEventArgs e) => Complete(new Cancelled());

    private static int? ToInt(NumberBox b) => double.IsNaN(b.Value) ? null : (int)b.Value;
}
