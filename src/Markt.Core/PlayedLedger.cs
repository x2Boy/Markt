using System.Text.Json;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>
/// How long each item was really played (forward progress only, never a jump) in earlier viewings that did not end as "watched".
/// It lets a resumed viewing add up to a watch, and stops PotPlayer's remembered position (for example the end, after a skip) from counting.
/// </summary>
public interface IPlayedLedger
{
    double Get(ScrobbleTarget target);
    void Set(ScrobbleTarget target, double seconds);
    void Clear(ScrobbleTarget target);
}

public sealed class InMemoryPlayedLedger : IPlayedLedger
{
    private readonly Dictionary<string, double> _seconds = new();
    public double Get(ScrobbleTarget target) => _seconds.TryGetValue(PlayedLedgerKey.Of(target), out var v) ? v : 0;
    public void Set(ScrobbleTarget target, double seconds) => _seconds[PlayedLedgerKey.Of(target)] = seconds;
    public void Clear(ScrobbleTarget target) => _seconds.Remove(PlayedLedgerKey.Of(target));
}

internal static class PlayedLedgerKey
{
    public static string Of(ScrobbleTarget t) => t switch { MovieTarget m => "m" + m.TraktId, EpisodeTarget e => "e" + e.EpisodeTraktId, _ => t.ToString() ?? "" };
}

/// <summary>The ledger on disk (played.json): Trakt ids and seconds only, the newest 300 items.</summary>
public sealed class JsonPlayedLedger : IPlayedLedger
{
    private sealed record Entry(double Seconds, DateTimeOffset At);

    private readonly object _lock = new();
    private readonly string _path;
    private readonly Dictionary<string, Entry> _entries = new();

    public JsonPlayedLedger(string? path = null)
    {
        _path = path ?? Path.Combine(MarktPaths.AppDataDir, "played.json");
        try
        {
            if (File.Exists(_path))
                foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_path)) ?? new()) _entries[k] = v;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { /* start empty */ }
    }

    public double Get(ScrobbleTarget target)
    {
        lock (_lock) return _entries.TryGetValue(PlayedLedgerKey.Of(target), out var e) ? e.Seconds : 0;
    }

    public void Set(ScrobbleTarget target, double seconds)
    {
        lock (_lock)
        {
            _entries[PlayedLedgerKey.Of(target)] = new Entry(seconds, DateTimeOffset.UtcNow);
            Save();
        }
    }

    public void Clear(ScrobbleTarget target)
    {
        lock (_lock)
        {
            if (_entries.Remove(PlayedLedgerKey.Of(target))) Save();
        }
    }

    private void Save()
    {
        try
        {
            foreach (var old in _entries.OrderByDescending(x => x.Value.At).Skip(300).Select(x => x.Key).ToList()) _entries.Remove(old);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_entries));
        }
        catch (IOException) { /* the ledger is a helper; losing a write is harmless */ }
    }
}
