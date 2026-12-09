using Markt.Core;
using Markt.App.Controls;
using Microsoft.UI.Dispatching;

namespace Markt.App;

/// <summary>
/// Decides how "which video is this?" reaches the person. The engine asks; this either shows the small search popup in the
/// corner at once ("popup" mode) or only raises <see cref="NeedsAttention"/> so a notification can say so ("notify" mode), and the
/// question waits until the person asks for it (tray menu or the Dashboard button, via <see cref="OpenPending"/>).
/// Either way the video keeps playing: nothing here blocks anything but this one identification. If the video ends or changes
/// (the engine cancels the token), the question simply disappears.
/// </summary>
internal sealed class IdentifyCoordinator(
    DispatcherQueue ui,
    Func<string> mode,
    Func<string, int, CancellationToken, Task<string?>>? posterFor,
    Func<string, CancellationToken, Task<IReadOnlyList<PromptCandidate>>>? liveSearch) : IPrompt
{
    private sealed record Pending(ConfirmationRequest Request, TaskCompletionSource<PromptResult> Answer);

    private QuickIdentifyWindow? _window;
    private Pending? _pending;

    /// <summary>True while a question is waiting for an answer (drives the yellow tray icon).</summary>
    public event Action<bool>? OpenChanged;

    /// <summary>"Notify" mode: a question has appeared but nothing was shown; the window should send a notification.</summary>
    public event Action<ConfirmationRequest>? NeedsAttention;

    /// <summary>A question appeared or was answered/cancelled (for the tray menu and the Dashboard button).</summary>
    public event Action? PendingChanged;

    public bool HasPending => _pending is not null;

    public Task<PromptResult> AskAsync(ConfirmationRequest request, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<PromptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.IsCancellationRequested || !ui.TryEnqueue(() => Begin(request, answer, ct))) answer.TrySetResult(new Cancelled());
        return answer.Task;
    }

    private void Begin(ConfirmationRequest request, TaskCompletionSource<PromptResult> answer, CancellationToken ct)
    {
        Finish(null, new Cancelled());                               // a question that is still open is replaced by the new one

        var pending = new Pending(request, answer);
        _pending = pending;
        ct.Register(() => ui.TryEnqueue(() => Finish(pending, new Cancelled())));   // the video ended or changed: forget the question

        OpenChanged?.Invoke(true);
        PendingChanged?.Invoke();

        if (IdentifyModes.Normalize(mode()) == IdentifyModes.Popup) Show(pending);
        else NeedsAttention?.Invoke(request);
    }

    /// <summary>Shows the popup for the waiting question (tray menu, Dashboard button).</summary>
    public void OpenPending()
    {
        if (_pending is { } pending) Show(pending);
    }

    private void Show(Pending pending)
    {
        _window ??= new QuickIdentifyWindow();
        var panel = new IdentifyPanel(pending.Request, posterFor, liveSearch);
        panel.Finished += result => Finish(pending, result);
        _window.Present(panel);
    }

    /// <summary>Ends the question: only the given one if it is still the current one, or whatever is current when null.</summary>
    private void Finish(Pending? only, PromptResult result)
    {
        if (_pending is not { } current || (only is not null && !ReferenceEquals(current, only))) return;
        _pending = null;
        _window?.Dismiss();
        current.Answer.TrySetResult(result);
        OpenChanged?.Invoke(false);
        PendingChanged?.Invoke();
    }

    /// <summary>The app is closing: drop the question and close the popup window.</summary>
    public void Shutdown()
    {
        Finish(null, new Cancelled());
        _window?.Close();
        _window = null;
    }
}
