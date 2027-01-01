using Markt.Trakt;

namespace Markt.Core;

/// <summary>The words History uses for what happened to an item.</summary>
public static class HistoryStatus
{
    public const string Identified = "Identified";
    public const string Watched = "Marked as watched";
    public const string NotWatched = "Not marked as watched";

    public static bool IsWatched(string? status) => string.Equals(status, Watched, StringComparison.Ordinal);
}

public enum ManualWatchOutcome { Recorded, Rejected, SignInNeeded, Unreachable }

/// <summary>What happened when "Watched" was pressed again. <see cref="StillWatched"/>: older watches of it remain on Trakt, so it stays watched.</summary>
public sealed record ManualUnwatchResult(ManualWatchOutcome Outcome, bool StillWatched = false);

/// <summary>"Mark as watched" on the History page: records the item in the Trakt history, now, and updates that History entry.</summary>
public sealed class ManualWatchService(ITraktHistory history, HistoryStore store, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly HashSet<(string Kind, int Id)> _checked = new();

    /// <summary>True once Trakt has been asked about this item (or it was marked/unmarked here): until then the button cannot know the truth.</summary>
    public bool IsChecked(HistoryEntry entry)
    {
        lock (_checked) return _checked.Contains((entry.Kind, entry.TraktId));
    }

    private void Checked(HistoryEntry entry)
    {
        lock (_checked) _checked.Add((entry.Kind, entry.TraktId));
    }

    /// <summary>
    /// Asks Trakt which of these items are already watched (on any device) and marks them so in the History list, newest first, one at a time.
    /// An item Trakt could not be asked about counts as checked (the button works; pressing it tells the truth).
    /// </summary>
    public async Task RefreshWatchedAsync(IEnumerable<HistoryEntry> entries, int max, Action onChecked, CancellationToken ct)
    {
        var todo = entries.Where(e => !IsChecked(e)).DistinctBy(e => (e.Kind, e.TraktId)).Take(max).ToList();
        foreach (var entry in todo)
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                if (store.IsWatched(entry)) { }
                else if (await history.IsWatchedAsync(entry.ToIdentity().Target, ct) == true) store.SetStatus(entry, HistoryStatus.Watched);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception)
            {
                // Whatever went wrong (no connection, a sign-in problem, an error page instead of Trakt's answer), this item counts as asked: the
                // button works and pressing it tells the truth. Leaving it "unchecked" would make the History page ask again at once, for ever.
            }
            Checked(entry);
            onChecked();
        }
    }

    /// <summary>
    /// Runs <see cref="RefreshWatchedAsync"/> pass after pass over what the page shows now, until nothing is left to ask, a pass makes no
    /// progress, the passes given are used up, or the token is cancelled. Returns how many items were asked about. It can never go round
    /// for ever: the History page used to look again after every pass and start another while anything was unchecked.
    /// </summary>
    public async Task<int> RefreshAllWatchedAsync(Func<IReadOnlyList<HistoryEntry>> shown, int perPass, int maxPasses, Action onChecked, CancellationToken ct)
    {
        var total = 0;
        for (var pass = 0; pass < maxPasses && !ct.IsCancellationRequested; pass++)
        {
            var entries = shown();
            var before = entries.Where(e => !IsChecked(e)).Select(e => (e.Kind, e.TraktId)).Distinct().Count();
            if (before == 0) break;
            await RefreshWatchedAsync(entries, perPass, onChecked, ct);
            var after = entries.Where(e => !IsChecked(e)).Select(e => (e.Kind, e.TraktId)).Distinct().Count();
            if (after >= before) break;                                  // no progress (cancelled, or nothing could be asked): stop here
            total += before - after;
        }
        return total;
    }

    public async Task<ManualWatchOutcome> MarkWatchedAsync(HistoryEntry entry, CancellationToken ct)
    {
        try
        {
            var result = await history.AddAsync(entry.ToIdentity().Target, _time.GetUtcNow(), ct);
            switch (result.Status)
            {
                case ScrobbleStatus.Ok:
                    Checked(entry);
                    store.SetStatus(entry, HistoryStatus.Watched);
                    return ManualWatchOutcome.Recorded;
                case ScrobbleStatus.Unauthorized:
                    return ManualWatchOutcome.SignInNeeded;
                case ScrobbleStatus.NotFound or ScrobbleStatus.Rejected:
                    return ManualWatchOutcome.Rejected;
                default:
                    return ManualWatchOutcome.Unreachable;
            }
        }
        catch (Exception ex) when (ex is NotSignedInException or ReauthenticationRequiredException)
        {
            return ManualWatchOutcome.SignInNeeded;
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or TraktApiException) && !ct.IsCancellationRequested)
        {
            return ManualWatchOutcome.Unreachable;
        }
    }

    /// <summary>"Watched" pressed again: takes the newest watch off Trakt. The item shows as not watched unless older watches remain.</summary>
    public async Task<ManualUnwatchResult> MarkNotWatchedAsync(HistoryEntry entry, CancellationToken ct)
    {
        try
        {
            var result = await history.RemoveLatestAsync(entry.ToIdentity().Target, ct);
            switch (result.Status)
            {
                case ScrobbleStatus.Ok:
                    Checked(entry);
                    store.SetStatus(entry, result.StillWatched ? HistoryStatus.Watched : HistoryStatus.Identified);
                    return new ManualUnwatchResult(ManualWatchOutcome.Recorded, result.StillWatched);
                case ScrobbleStatus.Unauthorized:
                    return new ManualUnwatchResult(ManualWatchOutcome.SignInNeeded);
                case ScrobbleStatus.NotFound or ScrobbleStatus.Rejected:
                    return new ManualUnwatchResult(ManualWatchOutcome.Rejected);
                default:
                    return new ManualUnwatchResult(ManualWatchOutcome.Unreachable);
            }
        }
        catch (Exception ex) when (ex is NotSignedInException or ReauthenticationRequiredException)
        {
            return new ManualUnwatchResult(ManualWatchOutcome.SignInNeeded);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or TraktApiException) && !ct.IsCancellationRequested)
        {
            return new ManualUnwatchResult(ManualWatchOutcome.Unreachable);
        }
    }
}
