using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Markt.Trakt;

public sealed record DetectedProxy(ProxyKind Kind, string Host, int Port, string Source)
{
    public string Url => ProxyEndpoint.Build(Kind, Host, Port)!;
}

/// <summary>
/// "Auto" proxy: finds a proxy that is active on this PC. First the one set in Windows (Settings > Network > Proxy), then the usual local
/// ports of proxy tools, each checked by really speaking SOCKS5 or HTTP CONNECT to it, so a web server that happens to listen on port 8080 is
/// not mistaken for a proxy. Nothing is sent to anyone except the local port being checked.
/// </summary>
public static class ProxyDetector
{
    /// <summary>The usual ports: plain SOCKS 1080, v2ray/Xray 10808-10811, Clash 7890/7891/7897, sing-box 2080, common HTTP proxies.</summary>
    public static readonly int[] CommonPorts = { 1080, 10808, 10809, 10810, 10811, 7890, 7891, 7897, 2080, 2081, 20170, 20171, 20172, 8080, 8118, 8888 };

    public static async Task<DetectedProxy?> DetectAsync(Func<Uri, Uri?>? systemProxy = null, IReadOnlyList<int>? ports = null,
        string host = ProxyEndpoint.DefaultHost, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (FromSystem(systemProxy) is { } system) return system;

        var list = ports ?? CommonPorts;
        var wait = timeout ?? TimeSpan.FromMilliseconds(700);
        var checks = list.Select(p => CheckPortAsync(host, p, wait, ct)).ToList();
        foreach (var check in checks)                       // in list order, so the answer does not depend on which port answered first
        {
            if (await check is { } found) return found;
        }
        return null;
    }

    private static DetectedProxy? FromSystem(Func<Uri, Uri?>? systemProxy)
    {
        try
        {
            var target = new Uri("https://api.trakt.tv/");
            var proxy = systemProxy is not null ? systemProxy(target) : HttpClient.DefaultProxy.GetProxy(target);
            if (proxy is null || proxy.Host.Equals(target.Host, StringComparison.OrdinalIgnoreCase)) return null;   // no proxy for this address
            var parsed = ProxyEndpoint.TryParse(proxy.GetLeftPart(UriPartial.Authority));
            return parsed is { Kind: { } kind } ? new DetectedProxy(kind, parsed.Host, parsed.Port, "the proxy set in Windows") : null;
        }
        catch (Exception ex) when (ex is UriFormatException or InvalidOperationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static async Task<DetectedProxy?> CheckPortAsync(string host, int port, TimeSpan wait, CancellationToken ct)
    {
        try
        {
            if (await SpeaksSocks5Async(host, port, wait, ct)) return new DetectedProxy(ProxyKind.Socks5, host, port, $"{host}:{port} (SOCKS5)");
            if (await SpeaksHttpProxyAsync(host, port, wait, ct)) return new DetectedProxy(ProxyKind.Http, host, port, $"{host}:{port} (HTTP)");
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
        return null;
    }

    /// <summary>A SOCKS5 server answers "version 5, no authentication" (05 00) to the greeting 05 01 00.</summary>
    private static async Task<bool> SpeaksSocks5Async(string host, int port, TimeSpan wait, CancellationToken ct)
    {
        using var client = await ConnectAsync(host, port, wait, ct);
        if (client is null) return false;
        var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct);
        var reply = await ReadAsync(stream, 2, wait, ct);
        return reply.Length == 2 && reply[0] == 0x05 && reply[1] == 0x00;
    }

    /// <summary>An HTTP proxy answers "200" to CONNECT. Any other answer (a web page, an error) means it is not a usable proxy.</summary>
    private static async Task<bool> SpeaksHttpProxyAsync(string host, int port, TimeSpan wait, CancellationToken ct)
    {
        using var client = await ConnectAsync(host, port, wait, ct);
        if (client is null) return false;
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("CONNECT api.trakt.tv:443 HTTP/1.1\r\nHost: api.trakt.tv:443\r\n\r\n"), ct);
        var reply = await ReadAsync(stream, 12, wait, ct);
        var text = Encoding.ASCII.GetString(reply);
        return text.StartsWith("HTTP/1.", StringComparison.Ordinal) && text.Length >= 12 && text.AsSpan(9, 3).SequenceEqual("200");
    }

    private static async Task<TcpClient?> ConnectAsync(string host, int port, TimeSpan wait, CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(wait);
            await client.ConnectAsync(host, port, cts.Token);
            return client;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            client.Dispose();
            if (ct.IsCancellationRequested) throw;
            return null;
        }
    }

    private static async Task<byte[]> ReadAsync(NetworkStream stream, int count, TimeSpan wait, CancellationToken ct)
    {
        var buffer = new byte[count];
        var got = 0;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        try
        {
            while (got < count)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(got, count - got), cts.Token);
                if (n == 0) break;
                got += n;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return buffer[..got];
    }
}
