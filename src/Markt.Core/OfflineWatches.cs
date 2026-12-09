using System.Text.Json;
using Markt.PotPlayer;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>
/// A video that was watched while Trakt could not be reached, so it could not be identified or recorded then. Kept on this PC only (it
/// holds the file name, which never leaves the PC except as a search title once the connection is back and the person agrees).
/// </summary>
public sealed record OfflineWatch(
    string WindowTitle, double DurationSeconds, double ProgressPercent, double PlayedSeconds, DateTimeOffset EndedAt, int Asked = 0)
{
    /// <summary>The file name as PotPlayer shows it, without the player's own suffix.</summary>
    public string FileName => PotPlayerTitle.Strip(WindowTitle);
}

public static class OfflineRules
{
    /// <summary>The watch counts like Trakt's own rule: at least 80% reached, and (unless the guard is off) really played for the set fraction.</summary>
    public static bool IsWorthKeeping(OfflineWatch w, double minPlayedFraction)
    {
        if (w.DurationSeconds <= 0 || string.IsNullOrWhiteSpace(w.FileName)) return false;
        if (w.ProgressPercent < ScrobbleCoordinator.TraktWatchedPercent) return false;
        return minPlayedFraction <= 0 || w.PlayedSeconds >= minPlayedFraction * w.DurationSeconds;
    }

    /// <summary>For the Activity log: why a video watched offline was not kept (so a missing popup is never a mystery).</summary>
    public static string WhyNotKept(OfflineWatch w, double minPlayedFraction)
    {
        if (w.DurationSeconds <= 0 || string.IsNullOrWhiteSpace(w.FileName)) return "Watched without a connection, but not noted: the length of the video was unknown.";
        if (w.ProgressPercent < ScrobbleCoordinator.TraktWatchedPercent)
            return $"Watched without a connection, but not noted: you stopped at {w.ProgressPercent:0.#}% (at least {ScrobbleCoordinator.TraktWatchedPercent:0.#}% is needed): {w.FileName}";
        var needed = minPlayedFraction * w.DurationSeconds;
        return $"Watched without a connection, but not noted: only {w.PlayedSeconds / 60:0.#} of {w.DurationSeconds / 60:0.#} min were really played " +
               $"(\"Counts as watched after\" needs {needed / 60:0.#} min; jumping ahead does not count): {w.FileName}";
    }
}

public interface IOfflineStore
{
    IReadOnlyList<OfflineWatch> Load();
    void Save(IReadOnlyList<OfflineWatch> items);
}

public sealed class JsonOfflineStore : IOfflineStore
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly string _path;

    public JsonOfflineStore(string? path = null) => _path = path ?? Path.Combine(MarktPaths.AppDataDir, "offline-watches.json");

    public IReadOnlyList<OfflineWatch> Load()
    {
        if (!File.Exists(_path)) return Array.Empty<OfflineWatch>();
        try { return JsonSerializer.Deserialize<List<OfflineWatch>>(File.ReadAllText(_path)) ?? new(); }
        catch (JsonException) { return Array.Empty<OfflineWatch>(); }
    }

    public void Save(IReadOnlyList<OfflineWatch> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(items, Pretty));
        File.Move(tmp, _path, overwrite: true);
    }
}

/// <summary>The notes about offline watches. Old ones (60 days) and the oldest beyond 100 are dropped.</summary>
public sealed class OfflineWatches
{
    public const int MaxItems = 100;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(60);

    private readonly IOfflineStore _store;
    private readonly object _lock = new();
    private readonly List<OfflineWatch> _items;
    private readonly TimeProvider _time;

    public OfflineWatches(IOfflineStore store, TimeProvider? time = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
        _items = store.Load().ToList();
        Expire();
    }

    public int Count { get { lock (_lock) return _items.Count; } }

    /// <summary>Oldest first, so they are asked about in the order they happened.</summary>
    public IReadOnlyList<OfflineWatch> Items { get { lock (_lock) return _items.OrderBy(i => i.EndedAt).ToList(); } }

    public void Add(OfflineWatch watch)
    {
        lock (_lock)
        {
            // the same file ending twice within a minute is one watch (a restarted poll, for example)
            if (_items.Any(i => i.WindowTitle == watch.WindowTitle && (i.EndedAt - watch.EndedAt).Duration() < TimeSpan.FromMinutes(1))) return;
            _items.Add(watch);
            Expire();
            Save();
        }
    }

    public void Remove(OfflineWatch watch)
    {
        lock (_lock)
        {
            if (_items.Remove(watch)) Save();
        }
    }

    public void Replace(OfflineWatch old, OfflineWatch updated)
    {
        lock (_lock)
        {
            var i = _items.IndexOf(old);
            if (i < 0) return;
            _items[i] = updated;
            Save();
        }
    }

    private void Expire()
    {
        var cutoff = _time.GetUtcNow() - MaxAge;
        _items.RemoveAll(i => i.EndedAt < cutoff);
        if (_items.Count > MaxItems)
        {
            var keep = _items.OrderByDescending(i => i.EndedAt).Take(MaxItems).ToList();
            _items.Clear();
            _items.AddRange(keep);
        }
    }

    private void Save()
    {
        try { _store.Save(_items.ToList()); }
        catch (IOException) { /* the notes in memory are still right for this run */ }
    }
}

/// <summary>Asks the person whether an offline watch should be recorded on Trakt (a notification with two buttons).</summary>
public interface IOfflineConfirm
{
    /// <returns>True = "Mark as watched", false = "Decline". Cancellation (the app is closing) throws or returns false; either keeps the note.</returns>
    Task<bool> ConfirmAsync(OfflineWatch watch, MediaIdentity identity, CancellationToken ct);

    /// <summary>Where the "which video is this?" question for this offline watch is shown (its own card), or null for the usual popup.</summary>
    IPrompt? PromptFor(OfflineWatch watch) => null;
}

public sealed record OfflineRecorded(MediaIdentity Identity, DateTimeOffset At, RecoveryOutcome Outcome);

/// <summary>
/// Turns notes about offline watches into Trakt history once Trakt can be reached: identify the file (the same pipeline as live
/// playback, so remembered answers, the file-name parser and the "which video is this?" question all work), ask the person to confirm
/// what Markt found, then record it with the ORIGINAL watch time (never "now"). A decline drops the note. If Trakt cannot be reached
/// the note simply stays for the next try.
/// </summary>
public sealed class OfflineReconciler(OfflineWatches watches, IdentificationService identifier, IOfflineConfirm confirm, PendingManager pending)
{
    /// <summary>A note is dropped after the person closed the question this many times.</summary>
    public const int MaxAsks = 3;

    public event Action<string>? Log;
    public event Action<OfflineRecorded>? Recorded;

    private readonly SemaphoreSlim _deliver = new(1, 1);      // delivery to Trakt is one at a time; the questions are not

    /// <summary>
    /// One pass over every note. All notes are looked up and asked about together (each one gets its own card), so the person can answer
    /// them in any order. False when the connection stopped it (try again later); true when nothing needs the network any more.
    /// </summary>
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        var results = await Task.WhenAll(watches.Items.Select(w => ProcessAsync(w, ct)));
        return results.All(done => done);
    }

    private async Task<bool> ProcessAsync(OfflineWatch watch, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;

        IdentificationOutcome outcome;
        try
        {
            outcome = await identifier.IdentifyAsync(watch.WindowTitle, TimeSpan.FromSeconds(watch.DurationSeconds), ct, remember: false,
                promptOverride: confirm.PromptFor(watch));
        }
        catch (Exception ex) when (MarktEngine.IsNetworkProblem(ex, ct)) { return false; }
        catch (OperationCanceledException) { return false; }

        switch (outcome)
        {
            case Identified found:
                await RecordAsync(watch, found, ct);
                break;

            case Skipped skipped:
                watches.Remove(watch);
                Log?.Invoke(skipped.Reason == Markt.Identification.SkipReason.IgnoredByUser
                    ? "Offline watch declined: " + watch.FileName
                    : $"Offline watch not recorded ({skipped.Reason}): {watch.FileName}");
                break;

            default:
                if (ct.IsCancellationRequested) return false;
                var asked = watch.Asked + 1;
                if (asked >= MaxAsks)
                {
                    watches.Remove(watch);
                    Log?.Invoke("Offline watch dropped (it was not identified): " + watch.FileName);
                }
                else watches.Replace(watch, watch with { Asked = asked });
                break;
        }
        return true;
    }

    private async Task RecordAsync(OfflineWatch watch, Identified found, CancellationToken ct)
    {
        // What the person picked themselves needs no second question; what Markt worked out (or remembered) does.
        var alreadyConfirmed = found.Source is "confirmed" or "sequence";
        if (!alreadyConfirmed)
        {
            bool yes;
            try { yes = await confirm.ConfirmAsync(watch, found.Identity, ct); }
            catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested) return;      // closing: keep the note, ask next time
            if (!yes)
            {
                watches.Remove(watch);
                Log?.Invoke("Offline watch declined: " + MediaLabel.Of(found.Identity));
                return;
            }
        }

        if (found.Source != "memory") identifier.Remember(watch.WindowTitle, found.Identity);

        var item = new PendingScrobble(found.Identity, Math.Max(watch.ProgressPercent, ScrobbleCoordinator.TraktWatchedPercent), watch.EndedAt);
        pending.Add(item);                      // from here on it is an ordinary undelivered item: it is never lost
        watches.Remove(watch);

        RecoveryOutcome outcome;
        await _deliver.WaitAsync(CancellationToken.None);
        try
        {
            var report = await pending.RecoverAsync(CancellationToken.None);
            outcome = report.Items.FirstOrDefault(r => r.Item == item)?.Outcome ?? RecoveryOutcome.StillPending;
        }
        finally { _deliver.Release(); }
        Log?.Invoke(outcome switch
        {
            RecoveryOutcome.Delivered => "Offline watch recorded on Trakt with its original time: " + MediaLabel.Of(found.Identity),
            RecoveryOutcome.AlreadyOnTrakt => "Offline watch was already on Trakt: " + MediaLabel.Of(found.Identity),
            RecoveryOutcome.Dropped => "Trakt would not accept the offline watch: " + MediaLabel.Of(found.Identity),
            _ => "Offline watch confirmed; it will reach Trakt as soon as Trakt can be reached: " + MediaLabel.Of(found.Identity),
        });
        Recorded?.Invoke(new OfflineRecorded(found.Identity, watch.EndedAt, outcome));
    }

    /// <summary>
    /// Runs for as long as the host does: whenever there are notes, the setting is on, and no video is being identified right now, it tries a
    /// pass, then waits (a minute while the connection is down, a few seconds otherwise).
    /// </summary>
    public async Task RunLoopAsync(Func<bool> enabled, Func<bool> busy, CancellationToken ct, TimeSpan? idle = null, TimeSpan? retry = null)
    {
        var idleWait = idle ?? TimeSpan.FromSeconds(20);
        var retryWait = retry ?? TimeSpan.FromSeconds(60);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var wait = idleWait;
                if (watches.Count > 0 && enabled() && !busy())
                {
                    try { if (!await RunOnceAsync(ct)) wait = retryWait; }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Log?.Invoke("Offline watches: " + ex.GetType().Name);
                        wait = retryWait;
                    }
                }
                await Task.Delay(wait, ct);
            }
        }
        catch (OperationCanceledException) { }
    }
}
