namespace Markt.Trakt;

/// <summary>
/// Pictures live on media.trakt.tv, which is often blocked on the same networks as Trakt itself. With a relay, requests for that host are
/// sent to <c>{relay}/media/...</c> instead (with the relay key), so posters arrive by the same road as everything else. Any other address
/// is left alone, and the key is never sent anywhere but the relay.
/// </summary>
public sealed class RelayMediaHandler : DelegatingHandler
{
    private readonly string _mediaBase;
    private readonly string _key;

    public RelayMediaHandler(HttpMessageHandler inner, Uri relayBase, string relayKey) : base(inner)
    {
        _mediaBase = relayBase.GetLeftPart(UriPartial.Authority) + relayBase.AbsolutePath.TrimEnd('/') + "/media";
        _key = relayKey;
    }

    public static bool IsMedia(Uri? u) => u is not null && u.Host.Equals("media.trakt.tv", StringComparison.OrdinalIgnoreCase);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsMedia(request.RequestUri))
        {
            request.RequestUri = new Uri(_mediaBase + request.RequestUri!.PathAndQuery);
            request.Headers.Remove("X-Relay-Key");
            request.Headers.Add("X-Relay-Key", _key);
        }
        return base.SendAsync(request, cancellationToken);
    }
}
