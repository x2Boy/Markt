using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Markt.Trakt;

public sealed record TraktToken(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

public interface ITokenStore
{
    Task<TraktToken?> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(TraktToken token, CancellationToken ct = default);
    Task DeleteAsync(CancellationToken ct = default);
}

public static class MarktPaths
{
    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Markt");
    public static string SettingsPath => Path.Combine(AppDataDir, "settings.json");
    public static string TokenPath => Path.Combine(AppDataDir, "trakt-token.bin");
}

/// <summary>
/// Tokens are encrypted with Windows DPAPI (current user) before touching the disk. Trakt rotates the refresh
/// token on every refresh, so writes go to a temp file first and are then swapped in, never leaving a half-written file.
/// </summary>
public sealed class DpapiTokenStore(string? path = null) : ITokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Markt.Trakt.v1");
    private readonly string _path = path ?? MarktPaths.TokenPath;

    public async Task<TraktToken?> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_path)) return null;
        try
        {
            var cipher = await File.ReadAllBytesAsync(_path, ct);
            var plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<TraktToken>(plain, Json.Options);
        }
        catch (CryptographicException) { return null; } // different Windows user/profile: sign in again
        catch (JsonException) { return null; }
    }

    public async Task SaveAsync(TraktToken token, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(token, Json.Options);
        var cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        var tmp = _path + ".tmp";
        await File.WriteAllBytesAsync(tmp, cipher, ct);
        File.Move(tmp, _path, overwrite: true);
    }

    public Task DeleteAsync(CancellationToken ct = default)
    {
        if (File.Exists(_path)) File.Delete(_path);
        return Task.CompletedTask;
    }
}

/// <summary>Non-secret settings (Client ID etc.) kept next to the token.</summary>
public sealed record TraktSettings(string ClientId, string? RedirectUri = null, string? ProxyUrl = null, string? RelayUrl = null, bool BypassSni = true, bool BypassAuto = false)
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public static TraktSettings? Load(string? path = null)
    {
        path ??= MarktPaths.SettingsPath;
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<TraktSettings>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    public void Save(string? path = null)
    {
        path ??= MarktPaths.SettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Pretty));
    }

    public TraktOptions ToOptions()
    {
        var o = new TraktOptions(ClientId);
        if (!string.IsNullOrWhiteSpace(RedirectUri)) o = o with { RedirectUri = RedirectUri };
        if (!string.IsNullOrWhiteSpace(ProxyUrl)) o = o with { ProxyUrl = ProxyUrl };
        // Handshake splitting: "on" by default for now (project decision). Modes: always (BypassSni), auto (BypassAuto, wins
        // over "always"), or off. A proxy replaces all of them because they cannot be combined.
        if (string.IsNullOrWhiteSpace(ProxyUrl))
        {
            if (BypassAuto) o = o with { BypassAuto = true };
            else if (BypassSni) o = o with { BypassSniFilter = true };
        }
        if (!string.IsNullOrWhiteSpace(RelayUrl))
        {
            var b = RelayUrl.TrimEnd('/');
            o = o with { ApiBase = new Uri(b + "/api/"), AuthBase = new Uri(b + "/auth/"), RelayKey = SecretStore.Load("relay-key") };
        }
        return o;
    }
}

/// <summary>Small named secrets (like the relay key), encrypted with Windows DPAPI for the current user.</summary>
public static class SecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Markt.Secret.v1");
    private static string PathFor(string name) => Path.Combine(MarktPaths.AppDataDir, name + ".bin");

    public static void Save(string name, string value)
    {
        Directory.CreateDirectory(MarktPaths.AppDataDir);
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        var tmp = PathFor(name) + ".tmp";
        File.WriteAllBytes(tmp, cipher);
        File.Move(tmp, PathFor(name), overwrite: true);
    }

    public static string? Load(string name)
    {
        var p = PathFor(name);
        if (!File.Exists(p)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(p), Entropy, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { return null; }
    }

    public static void Delete(string name)
    {
        var p = PathFor(name);
        if (File.Exists(p)) File.Delete(p);
    }
}
