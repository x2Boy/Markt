using System.Text.Json;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>Where one History item was last played from.</summary>
public sealed record PlayLink(string Kind, int TraktId, string Location, DateTimeOffset At);

/// <summary>
/// Remembers, for every item in History, the full path or stream address it was last played from, so the History page's Play button can
/// open it again in PotPlayer. Stays on this PC (playlinks.json): a stream address may contain an access token, so it is never logged,
/// shown or sent anywhere. Separate from History, which holds only Trakt ids and titles.
/// </summary>
public sealed class PlayLinkStore
{
    public const int MaxEntries = HistoryStore.MaxEntries;
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, PlayLink> _links;

    public PlayLinkStore(string? path = null)
    {
        _path = path ?? Path.Combine(MarktPaths.AppDataDir, "playlinks.json");
        _links = Load();
    }

    private static string KeyOf(string kind, int traktId) => kind + ":" + traktId;

    public static string KeyOf(HistoryEntry e) => KeyOf(e.Kind, e.TraktId);

    /// <summary>Notes where this item is playing from now. The newest play wins.</summary>
    public void Record(MediaIdentity id, string? location, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(location)) return;
        var kind = id.Target is EpisodeTarget ? "episode" : "movie";
        var traktId = id.Target is EpisodeTarget e ? e.EpisodeTraktId : ((MovieTarget)id.Target).TraktId;
        lock (_lock)
        {
            _links[KeyOf(kind, traktId)] = new PlayLink(kind, traktId, location.Trim(), at);
            if (_links.Count > MaxEntries)
                foreach (var old in _links.Values.OrderBy(l => l.At).Take(_links.Count - MaxEntries).ToList())
                    _links.Remove(KeyOf(old.Kind, old.TraktId));
            Save();
        }
    }

    public string? Get(string kind, int traktId)
    {
        lock (_lock) return _links.TryGetValue(KeyOf(kind, traktId), out var l) ? l.Location : null;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _links.Clear();
            Save();
        }
    }

    private Dictionary<string, PlayLink> Load()
    {
        var map = new Dictionary<string, PlayLink>();
        if (!File.Exists(_path)) return map;
        try
        {
            foreach (var l in JsonSerializer.Deserialize<List<PlayLink>>(File.ReadAllText(_path)) ?? new())
                if (!string.IsNullOrWhiteSpace(l.Location)) map[KeyOf(l.Kind, l.TraktId)] = l;
        }
        catch (JsonException) { }
        return map;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_links.Values.ToList(), Pretty));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (IOException) { /* the memory copy is right for this run */ }
    }
}
