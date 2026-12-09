using System.Text.Json;
using Markt.Trakt;

namespace Markt.Core;

public sealed record ProfileSnapshot(string Name, string? AvatarUrl);

/// <summary>
/// The last known Trakt name and picture address, so the window can show them the moment it opens, even when Trakt is slow or
/// unreachable at that moment. Local only (profile.json).
/// </summary>
public sealed class ProfileCache(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(MarktPaths.AppDataDir, "profile.json");

    public ProfileSnapshot? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var s = JsonSerializer.Deserialize<ProfileSnapshot>(File.ReadAllText(_path));
            return s is { Name.Length: > 0 } ? s : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    public void Save(string? name, string? avatarUrl)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new ProfileSnapshot(name.Trim(), avatarUrl)));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (IOException) { /* not important: it is only a convenience */ }
    }
}
