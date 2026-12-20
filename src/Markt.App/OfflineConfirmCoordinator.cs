using Markt.App.Controls;
using Markt.Core;
using Microsoft.UI.Dispatching;

namespace Markt.App;

/// <summary>
/// Shows "Confirm what you watched offline": one window in the middle of the screen with one card per video watched without a connection.
/// A video Markt could work out gets a "Confirm / Decline" card; one it could not gets the search question (names, posters, live
/// results). All of them are open together and can be answered in any order. If the app closes first, or "Ask me later" is pressed, the
/// questions are cancelled and the notes stay for the next time.
/// </summary>
internal sealed class OfflineConfirmCoordinator(
    DispatcherQueue ui,
    Func<MediaIdentity, CancellationToken, Task<string?>> posterFor,
    Func<string, int, CancellationToken, Task<string?>>? thumbFor,
    Func<string, CancellationToken, Task<IReadOnlyList<PromptCandidate>>>? liveSearch) : IOfflineConfirm
{
    private OfflineConfirmWindow? _window;

    private DispatcherQueue Ui => ui;
    private Func<string, int, CancellationToken, Task<string?>>? ThumbFor => thumbFor;
    private Func<string, CancellationToken, Task<IReadOnlyList<PromptCandidate>>>? LiveSearch => liveSearch;

    private OfflineConfirmWindow GetWindow() => _window ??= new OfflineConfirmWindow();

    public async Task<bool> ConfirmAsync(OfflineWatch watch, MediaIdentity identity, CancellationToken ct)
    {
        string? poster = null;
        try
        {
            var load = posterFor(identity, ct);
            if (await Task.WhenAny(load, Task.Delay(TimeSpan.FromSeconds(4), ct)) == load) poster = await load;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* no poster: the card is shown without one */ }

        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (title, subtitle) = Names(identity);

        if (!ui.TryEnqueue(() => GetWindow().ShowConfirm(watch, title, subtitle, poster,
                yes => answer.TrySetResult(yes), () => answer.TrySetCanceled())))
            throw new OperationCanceledException();

        using (ct.Register(() => answer.TrySetCanceled()))
        {
            try { return await answer.Task; }
            finally { ui.TryEnqueue(() => _window?.Remove(watch)); }
        }
    }

    public IPrompt? PromptFor(OfflineWatch watch) => new OfflinePrompt(this, watch);

    private sealed class OfflinePrompt(OfflineConfirmCoordinator owner, OfflineWatch watch) : IPrompt
    {
        public async Task<PromptResult> AskAsync(ConfirmationRequest request, CancellationToken ct)
        {
            var answer = new TaskCompletionSource<PromptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (ct.IsCancellationRequested || !owner.Ui.TryEnqueue(() =>
            {
                var panel = new IdentifyPanel(request, owner.ThumbFor, owner.LiveSearch, offline: true);
                panel.Finished += result => answer.TrySetResult(result);
                owner.GetWindow().ShowQuestion(watch, panel, () => panel.RaiseNotNow());
            }))
                return new Cancelled();

            using (ct.Register(() => answer.TrySetResult(new Cancelled())))
            {
                try { return await answer.Task; }
                finally { owner.Ui.TryEnqueue(() => owner._window?.Remove(watch)); }
            }
        }
    }

    /// <summary>The app is closing: close the window; whatever is open stays noted.</summary>
    public void Shutdown()
    {
        _window?.CancelAll();
        _window?.Close();
        _window = null;
    }

    private static (string Title, string? Subtitle) Names(MediaIdentity id) =>
        id is { Season: { } s, Episode: { } e }
            ? (id.Title, $"S{s:00}E{e:00}" + (string.IsNullOrEmpty(id.EpisodeTitle) ? "" : " – " + id.EpisodeTitle))
            : (id.Year is { } y ? $"{id.Title} ({y})" : id.Title, null);
}
