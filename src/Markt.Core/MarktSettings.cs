using System.Text.Json;
using Markt.Identification;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>The user's everyday choices (the Trakt connection settings are stored separately). Edited by the settings window.</summary>
public sealed record MarktSettings
{
    public double MinimumMinutes { get; init; } = 15;
    public bool TrackStreams { get; init; } = true;
    /// <summary>Fraction of a video that must really be played before it counts as watched (0 switches the guard off).</summary>
    public double MinPlayedFraction { get; init; } = 0.8;
    public IReadOnlyList<string> WatchedFolders { get; init; } = Array.Empty<string>();
    /// <summary>One option per format.</summary>
    public IReadOnlyList<string> Extensions { get; init; } = TrackingSettings.DefaultExtensions().OrderBy(e => e).ToList();
    public bool ShowNotifications { get; init; } = true;
    /// <summary>Closing the window keeps Markt running in the notification area (tray icon). Exit is in the tray menu.</summary>
    public bool CloseToTray { get; init; } = true;
    /// <summary>
    /// What happens when a video cannot be identified by itself: "popup" = a small search popup in the corner (default), or
    /// "notify" = only a notification; the person searches later from the tray icon or the Dashboard.
    /// </summary>
    public string IdentifyMode { get; init; } = IdentifyModes.Popup;
    /// <summary>Where PotPlayer is, if it cannot be found by itself. Empty = find it automatically. The launcher reads this too.</summary>
    public string PotPlayerPath { get; init; } = "";
    /// <summary>How Markt gets started: see <see cref="StartModes"/>. The default is "watch" (a tiny helper starts Markt with PotPlayer).</summary>
    public string StartMode { get; init; } = StartModes.Watch;
    /// <summary>
    /// The person has picked a start mode themselves. Until then Markt switches the default ("watch") on by itself, silently, the first
    /// time it can, because the other modes need the person to set something up.
    /// </summary>
    public bool StartModeChosen { get; init; }
    /// <summary>Posters and the profile picture are always on now; the field stays so older settings files still load.</summary>
    public bool ShowArtwork { get; init; } = true;
    /// <summary>"poster" (the season's poster, zoomed to fill the card) or "backdrop" (a wide picture from the show or movie).</summary>
    public string HeroPicture { get; init; } = "poster";
    /// <summary>
    /// "Short looks": opening a video only to see whether you want to watch it must not fill Trakt's "continue watching" list. While this is
    /// on, Markt still identifies the video and shows everything as usual, but tells Trakt nothing until the video has really been played
    /// for <see cref="ShortLookMinutes"/>.
    /// </summary>
    public bool IgnoreShortLooks { get; init; }
    public double ShortLookMinutes { get; init; } = 5;
    /// <summary>
    /// Keep a note of videos watched without a connection to Trakt, and offer to mark them as watched when the connection is back
    /// (the person confirms each one). Notes hold the file name, so they stay on this PC only.
    /// </summary>
    public bool TrackOffline { get; init; } = true;

    /// <summary>Look for a new version of Markt on GitHub now and then (about every 12 hours while Markt runs). Nothing else is sent.</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>"Lock the window size" (Notifications page): the window keeps the size it had when this was switched on and cannot be resized or maximised.</summary>
    public bool LockWindowSize { get; init; }

    /// <summary>History page: list each episode or movie once (its latest play, moved to the top when played again) instead of every play.</summary>
    public bool UniqueHistory { get; init; }

    /// <summary>"system" (follow Windows, the default), "light" or "dark".</summary>
    public string Theme { get; init; } = "system";
    public int LockedWindowWidth { get; init; }
    public int LockedWindowHeight { get; init; }

    /// <summary>What the scrobbling rules need from these settings.</summary>
    public ScrobbleSettings ToScrobble() => new()
    {
        MinPlayedFraction = MinPlayedFraction,
        MinPlayedBeforeSending = IgnoreShortLooks ? TimeSpan.FromMinutes(Math.Max(1, ShortLookMinutes)) : TimeSpan.Zero,
    };

    public TrackingSettings ToTracking() => new()
    {
        TrackStreams = TrackStreams,
        MinimumDuration = TimeSpan.FromMinutes(Math.Max(0, MinimumMinutes)),
        WatchedFolders = WatchedFolders,
        AllowedExtensions = new HashSet<string>(Extensions, StringComparer.OrdinalIgnoreCase),
    };
}

public sealed class JsonSettingsStore(string? path = null)
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly string _path = path ?? Path.Combine(MarktPaths.AppDataDir, "app-settings.json");

    /// <summary>Defaults if the file is missing or damaged.</summary>
    public MarktSettings Load()
    {
        if (!File.Exists(_path)) return new MarktSettings();
        try { return JsonSerializer.Deserialize<MarktSettings>(File.ReadAllText(_path)) ?? new MarktSettings(); }
        catch (JsonException) { return new MarktSettings(); }
    }

    public void Save(MarktSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Pretty));
        File.Move(tmp, _path, overwrite: true);
    }
}

public static class IdentifyModes
{
    public const string Popup = "popup";
    public const string Notify = "notify";

    /// <summary>Anything unknown (an old or edited file) means the default.</summary>
    public static string Normalize(string? mode) => mode == Notify ? Notify : Popup;
}

/// <summary>The three ways Markt can be started. The default is <see cref="Watch"/>: it works however PotPlayer is opened and needs no set-up.</summary>
public static class StartModes
{
    /// <summary>Only when PotPlayer is opened through the shortcut or "Open with". Nothing runs in the background. Markt ends with PotPlayer.</summary>
    public const string Launcher = "launcher";

    /// <summary>A tiny helper starts with Windows and starts Markt whenever PotPlayer starts, however it was opened. Markt ends with PotPlayer.</summary>
    public const string Watch = "watch";

    /// <summary>Markt itself starts with Windows and stays in the notification area, waiting for PotPlayer again and again.</summary>
    public const string Always = "always";

    /// <summary>Anything unknown (an old or edited file) means the default: the helper.</summary>
    public static string Normalize(string? mode) => mode is Launcher or Always ? mode : Watch;
}
