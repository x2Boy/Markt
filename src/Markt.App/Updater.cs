using Velopack;
using Velopack.Sources;

namespace Markt.App;

/// <summary>
/// Updates through GitHub Releases (Velopack). It only works for a copy installed by the installer; a copy run from a zip or from Visual
/// Studio simply reports that it cannot update itself. Only the version list and the new files are downloaded; nothing is sent about you.
/// </summary>
internal sealed class Updater
{
    private readonly UpdateManager? _manager;
    private UpdateInfo? _found;

    public Updater()
    {
        try { _manager = new UpdateManager(new GithubSource(AppInfo.RepositoryUrl, null, false)); }
        catch (Exception) { _manager = null; }
    }

    /// <summary>True when this copy was put in place by the installer.</summary>
    public bool CanUpdate
    {
        get { try { return _manager?.IsInstalled == true; } catch (Exception) { return false; } }
    }

    /// <summary>The newer version found by <see cref="CheckAsync"/>, if any.</summary>
    public string? FoundVersion => _found?.TargetFullRelease.Version.ToString();

    /// <summary>Asks GitHub for a newer version. Returns its version number, or null when this is the newest.</summary>
    public async Task<string?> CheckAsync()
    {
        if (_manager is null) return null;
        _found = await _manager.CheckForUpdatesAsync();
        return FoundVersion;
    }

    public async Task DownloadAsync(Action<int> progress)
    {
        if (_manager is null || _found is null) return;
        await _manager.DownloadUpdatesAsync(_found, progress);
    }

    /// <summary>Quits Markt, swaps in the new version and starts it again.</summary>
    public void ApplyAndRestart()
    {
        if (_manager is null || _found is null) return;
        _manager.ApplyUpdatesAndRestart(_found.TargetFullRelease);
    }
}
