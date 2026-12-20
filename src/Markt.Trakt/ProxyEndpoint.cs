namespace Markt.Trakt;

/// <summary>The kinds of proxy the Connection page offers. <see cref="Auto"/> means "find the one that is running on this PC".</summary>
public enum ProxyKind { Auto, Http, Https, Socks5, Socks4 }

/// <summary>A proxy as the person types it (kind, host, port) and as .NET wants it (one address with a scheme).</summary>
public sealed record ProxyAddress(ProxyKind? Kind, string Host, int Port);

public static class ProxyEndpoint
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 1080;

    /// <summary>The name saved in settings and shown in the list.</summary>
    public static string Name(ProxyKind kind) => kind switch
    {
        ProxyKind.Auto => "auto",
        ProxyKind.Http => "http",
        ProxyKind.Https => "https",
        ProxyKind.Socks4 => "socks4",
        _ => "socks5",
    };

    /// <summary>Anything unknown (an empty or older settings file) is SOCKS5, the most common local proxy.</summary>
    public static ProxyKind FromName(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "auto" => ProxyKind.Auto,
        "http" => ProxyKind.Http,
        "https" => ProxyKind.Https,
        "socks4" or "socks4a" => ProxyKind.Socks4,
        _ => ProxyKind.Socks5,
    };

    /// <summary>The address .NET needs, for example <c>socks5://127.0.0.1:10810</c>. Null for Auto (it has to be found first).
    /// SOCKS4 is written as socks4a, which also lets the proxy look up names, so it works where the local DNS is filtered.</summary>
    public static string? Build(ProxyKind kind, string? host, int? port)
    {
        if (kind == ProxyKind.Auto) return null;
        var h = (host ?? "").Trim();
        if (h.Length == 0) return null;
        if (h.Contains(':') && !h.StartsWith('[')) h = "[" + h + "]";             // a bare IPv6 address
        var scheme = kind == ProxyKind.Socks4 ? "socks4a" : Name(kind);
        return $"{scheme}://{h}:{port ?? DefaultPort}";
    }

    /// <summary>Reads what a person might type or paste: <c>10810</c> is not enough, but <c>127.0.0.1:10810</c>, <c>localhost</c>,
    /// <c>[::1]:1080</c> and <c>socks5://127.0.0.1:10810</c> all are. The kind is null when the text does not say.</summary>
    public static ProxyAddress? TryParse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;

        ProxyKind? kind = null;
        var at = t.IndexOf("://", StringComparison.Ordinal);
        if (at >= 0)
        {
            var scheme = t[..at].ToLowerInvariant();
            kind = scheme switch
            {
                "http" => ProxyKind.Http,
                "https" => ProxyKind.Https,
                "socks5" or "socks5h" => ProxyKind.Socks5,
                "socks4" or "socks4a" => ProxyKind.Socks4,
                _ => null,
            };
            if (kind is null) return null;
            t = t[(at + 3)..];
        }
        t = t.TrimEnd('/');
        if (t.Length == 0 || t.Any(c => char.IsWhiteSpace(c) || c is '/' or '@' or '?' or '#')) return null;

        if (!Uri.TryCreate("tcp://" + t, UriKind.Absolute, out var u) || u.Host.Length == 0) return null;
        var host = u.HostNameType == UriHostNameType.IPv6 ? u.Host.Trim('[', ']') : u.Host;
        return new ProxyAddress(kind, host, u.Port < 0 ? DefaultPort : u.Port);       // an unknown scheme has no default port: -1
    }

    /// <summary>Null when the host and port can be used; otherwise what is wrong, in plain words.</summary>
    public static string? Validate(ProxyKind kind, string? host, string? portText)
    {
        if (kind == ProxyKind.Auto) return null;                                  // found automatically, nothing to check
        var h = (host ?? "").Trim();
        if (h.Length == 0) return "Enter the proxy address, for example 127.0.0.1.";
        if (h.Contains("://") || h.Any(char.IsWhiteSpace) || h.Contains('/'))
            return "The proxy address is only the host (for example 127.0.0.1). The type and the port have their own boxes.";
        if (!int.TryParse((portText ?? "").Trim(), out var port) || port is < 1 or > 65535)
            return "The port must be a number between 1 and 65535, for example 1080.";
        return null;
    }
}
