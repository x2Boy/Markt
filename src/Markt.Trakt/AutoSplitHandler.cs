using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Markt.Trakt;

/// <summary>
/// "Auto" mode for handshake splitting: try a normal connection first; if the secure handshake is cut (a TLS error or a
/// connection reset, not a DNS or timeout problem), repeat the request with the split handshake and remember that host for the
/// rest of this run, so later requests go straight to the working path. A request is only repeated when it failed before
/// anything was exchanged, so nothing can be sent twice.
/// </summary>
public sealed class AutoSplitHandler : DelegatingHandler
{
    private readonly HttpMessageInvoker _split;
    private readonly ConcurrentDictionary<string, bool> _needsSplit = new(StringComparer.OrdinalIgnoreCase);

    public AutoSplitHandler(HttpMessageHandler normal, HttpMessageHandler split) : base(normal) =>
        _split = new HttpMessageInvoker(split);

    public IReadOnlyCollection<string> HostsNeedingSplit => _needsSplit.Keys.ToList();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var host = request.RequestUri!.Host;
        if (_needsSplit.ContainsKey(host)) return await _split.SendAsync(request, cancellationToken);

        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex) when (LooksLikeHandshakeBlock(ex))
        {
            var response = await _split.SendAsync(request, cancellationToken); // if this fails too, the host is simply unreachable
            _needsSplit[host] = true;
            return response;
        }
    }

    public static bool LooksLikeHandshakeBlock(HttpRequestException ex) => ex.InnerException switch
    {
        AuthenticationException => true,                                         // TLS handshake failed or was tampered with
        IOException io => io.InnerException is SocketException se ? IsReset(se) : true,
        SocketException s => IsReset(s),
        _ => false,                                                              // DNS failure, refused, etc.: not a name filter
    };

    private static bool IsReset(SocketException s) =>
        s.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _split.Dispose();
        base.Dispose(disposing);
    }
}
