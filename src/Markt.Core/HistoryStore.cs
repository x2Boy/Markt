using System.Text.Json;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>One thing Markt recognised. Local only; holds Trakt ids and titles, never file paths.</summary>
public sealed record HistoryEntry(
    DateTimeOffset At, string Kind, int TraktId, string Title, int? Year, int? Season, int? Episode,
    string? EpisodeTitle, int? ShowTraktId, string Source, string Status)
{
    public MediaIdentity ToIdentity() => new(
        Kind == "episode" ? new EpisodeTarget(TraktId) : new MovieTarget(TraktId),
        Title, Year, Season, Episode, EpisodeTitle, ShowTraktId);
}

/// <summary>One line of the History page: the entry to show, and how many plays of it the list holds (1 unless "show each item once" is on).</summary>
public sealed record HistoryItem(HistoryEntry Entry, int Plays);

/// <summary>The History page's data: everything that was identified, newest first (the last 500), kept on this PC.</summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 500;
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<HistoryEntry> _entries;   // newest first

    public event Action? Changed;

    public HistoryStore(string? path = null)
    {
        _path = path ?? Path.Combine(MarktPaths.AppDataDir, "history.json");
        _entries = Load();
    }

    public IReadOnlyList<HistoryEntry> Entries { get { lock (_lock) return _entries.ToList(); } }

    /// <summary>
    /// What the History page lists. Every play (the default), or with <paramref name="unique"/> each episode or movie once: its latest play,
    /// at the position of that play (so playing something again moves it to the top). Nothing is deleted either way, so the choice can be
    /// switched back and forth. <paramref name="newestFirst"/> must be in the store's order.
    /// </summary>
    public static IReadOnlyList<HistoryItem> Items(IEnumerable<HistoryEntry> newestFirst, bool unique)
    {
        if (!unique) return newestFirst.Select(e => new HistoryItem(e, 1)).ToList();
        var order = new List<(string Kind, int Id)>();
        var latest = new Dictionary<(string Kind, int Id), HistoryEntry>();
        var plays = new Dictionary<(string Kind, int Id), int>();
        foreach (var e in newestFirst)
        {
            var key = (e.Kind, e.TraktId);
            if (latest.TryAdd(key, e)) order.Add(key);
            plays[key] = plays.GetValueOrDefault(key) + 1;
        }
        return order.Select(k => new HistoryItem(latest[k], plays[k])).ToList();
    }

    /// <summary>Adds an entry; playing the same thing again within 10 minutes only refreshes its time.</summary>
    public void RecordIdentified(MediaIdentity id, string source, DateTimeOffset at)
    {
        lock (_lock)
        {
            var kind = id.Target is EpisodeTarget ? "episode" : "movie";
            var traktId = id.Target is EpisodeTarget e ? e.EpisodeTraktId : ((MovieTarget)id.Target).TraktId;

            var recent = _entries.FindIndex(x => x.Kind == kind && x.TraktId == traktId && (at - x.At).Duration() < TimeSpan.FromMinutes(10));
            if (recent >= 0) _entries.RemoveAt(recent);

            // Watched belongs to the item, not to one play of it: opening something already marked as watched shows it as watched.
            var status = _entries.Any(x => x.Kind == kind && x.TraktId == traktId && HistoryStatus.IsWatched(x.Status))
                ? HistoryStatus.Watched : HistoryStatus.Identified;
            Insert(new HistoryEntry(at, kind, traktId, id.Title, id.Year, id.Season, id.Episode, id.EpisodeTitle,
                id.ShowTraktId, source, status));
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Adds something that is already on Trakt as watched (for example an offline watch that was confirmed), at its real time.</summary>
    public void RecordWatched(MediaIdentity id, string source, DateTimeOffset at)
    {
        lock (_lock)
        {
            var kind = id.Target is EpisodeTarget ? "episode" : "movie";
            var traktId = id.Target is EpisodeTarget e ? e.EpisodeTraktId : ((MovieTarget)id.Target).TraktId;
            Insert(new HistoryEntry(at, kind, traktId, id.Title, id.Year, id.Season, id.Episode, id.EpisodeTitle,
                id.ShowTraktId, source, HistoryStatus.Watched));
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Keeps the list newest first by the time of the watch (an offline watch from yesterday goes below today's).</summary>
    private void Insert(HistoryEntry entry)
    {
        var index = _entries.FindIndex(x => x.At <= entry.At);
        _entries.Insert(index < 0 ? _entries.Count : index, entry);
        if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
    }

    /// <summary>True when this item (every play of it in the list) counts as watched: one entry marked is enough.</summary>
    public bool IsWatched(HistoryEntry entry)
    {
        lock (_lock) return _entries.Any(x => x.Kind == entry.Kind && x.TraktId == entry.TraktId && HistoryStatus.IsWatched(x.Status));
    }

    /// <summary>Sets the status of EVERY entry of this item (the History page's button): the same episode played five times is one item.</summary>
    public void SetStatus(HistoryEntry entry, string status)
    {
        lock (_lock)
        {
            var changed = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Kind != entry.Kind || _entries[i].TraktId != entry.TraktId || _entries[i].Status == status) continue;
                _entries[i] = _entries[i] with { Status = status };
                changed = true;
            }
            if (!changed) return;
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Updates every entry of this item (for example to "Marked as watched").</summary>
    public void SetStatus(MediaIdentity id, string status)
    {
        lock (_lock)
        {
            var traktId = id.Target is EpisodeTarget e ? e.EpisodeTraktId : ((MovieTarget)id.Target).TraktId;
            var kind = id.Target is EpisodeTarget ? "episode" : "movie";
            var any = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Kind != kind || _entries[i].TraktId != traktId) continue;
                _entries[i] = _entries[i] with { Status = status };
                any = true;
            }
            if (!any) return;
            Save();
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            Save();
        }
        Changed?.Invoke();
    }

    private List<HistoryEntry> Load()
    {
        if (!File.Exists(_path)) return new();
        try { return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(_path)) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, Pretty));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (IOException) { /* the list in memory is still right for this run */ }
    }
}
