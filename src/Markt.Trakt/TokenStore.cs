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

    /// <summary>"Use my relay" (always). A saved <see cref="RelayUrl"/> alone only makes the relay the last try of Automatic.</summary>
    public bool UseRelay { get; init; }

    // What the person entered for a proxy, remembered even while another connection method is chosen, so it never has to be typed again.
    // ProxyUrl above stays "the proxy in use": it is only set while the proxy method is chosen.
    public string? ProxyType { get; init; }
    public string? ProxyHost { get; init; }
    public int? ProxyPort { get; init; }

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

    /// <summary>
    /// The options for the saved choices. <paramref name="route"/> is the way the connection check found in Automatic mode (null in every
    /// other mode); <paramref name="relayKey"/> is for when the key has not been saved yet (tests, the Test button).
    /// </summary>
    public TraktOptions ToOptions(TraktRoute? route = null, string? relayKey = null)
    {
        var o = new TraktOptions(ClientId);
        if (!string.IsNullOrWhiteSpace(RedirectUri)) o = o with { RedirectUri = RedirectUri };

        var hasRelay = !string.IsNullOrWhiteSpace(RelayUrl);
        if (hasRelay && (UseRelay || route == TraktRoute.Relay))
        {
            var b = RelayUrl!.TrimEnd('/');
            return o with { ApiBase = new Uri(b + "/api/"), AuthBase = new Uri(b + "/auth/"), RelayBase = new Uri(b + "/"),
                            RelayKey = relayKey ?? SecretStore.Load("relay-key") };
        }

        if (!string.IsNullOrWhiteSpace(ProxyUrl)) return o with { ProxyUrl = ProxyUrl };   // a proxy replaces the handshake workarounds

        // Handshake splitting: "on" by default for now (project decision). Modes: always (BypassSni), auto (BypassAuto, wins
        // over "always"), or off. In Automatic mode the connection check says whether splitting is needed at all: when the
        // normal way works, the automatic handler stays only as a safety net for a network that changes in the middle of a session.
        if (BypassAuto) return route == TraktRoute.Split ? o with { BypassSniFilter = true } : o with { BypassAuto = true };
        if (BypassSni) return o with { BypassSniFilter = true };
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
