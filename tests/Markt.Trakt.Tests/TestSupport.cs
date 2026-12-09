using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Markt.Trakt;

public sealed record RecordedRequest(HttpMethod Method, string Url, string? Authorization, string? ApiKey, string? Body, string? RelayKey = null)
{
    public string[] BodyProperties()
    {
        if (Body is null) return Array.Empty<string>();
        using var doc = JsonDocument.Parse(Body);
        return doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }
}

public sealed class FakeHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _queue = new();
    public List<RecordedRequest> Requests { get; } = new();

    public void Enqueue(HttpStatusCode code, string json = "{}", int? retryAfterSeconds = null) =>
        _queue.Enqueue(() =>
        {
            var r = new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (retryAfterSeconds is { } s) r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(s));
            return r;
        });

    public void EnqueueThrow(Exception ex) => _queue.Enqueue(() => throw ex);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        request.Headers.TryGetValues("trakt-api-key", out var keys);
        request.Headers.TryGetValues("x-relay-key", out var relayKeys);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsoluteUri, // AbsoluteUri keeps %-escapes, like the real wire format
            request.Headers.Authorization?.ToString(), keys?.FirstOrDefault(), body, relayKeys?.FirstOrDefault()));
        if (_queue.Count == 0) throw new InvalidOperationException("Unexpected request to " + request.RequestUri);
        return _queue.Dequeue()();
    }
}

public sealed class MemoryTokenStore : ITokenStore
{
    public TraktToken? Token { get; set; }
    public Task<TraktToken?> LoadAsync(CancellationToken ct = default) => Task.FromResult(Token);
    public Task SaveAsync(TraktToken token, CancellationToken ct = default) { Token = token; return Task.CompletedTask; }
    public Task DeleteAsync(CancellationToken ct = default) { Token = null; return Task.CompletedTask; }
}

public sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class Rig
{
    public FakeHandler Handler { get; } = new();
    public MemoryTokenStore Store { get; } = new();
    public ManualTime Time { get; } = new(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
    public TraktAuthClient Auth { get; }
    public TraktTokenManager Tokens { get; }
    public TraktApiClient Api { get; }

    public Rig(TraktOptions? options = null)
    {
        options ??= new TraktOptions("client123");
        var http = TraktHttp.CreateClient(options, Handler);
        Auth = new TraktAuthClient(http, options, Time);
        Tokens = new TraktTokenManager(Store, Auth, Time);
        Api = new TraktApiClient(http, Tokens);
    }

    public void SignInWithTokenValidFor(TimeSpan validFor, string access = "AT", string refresh = "RT") =>
        Store.Token = new TraktToken(access, refresh, Time.Now + validFor);

    public string TokenJson(string access, string refresh) =>
        $$"""{"access_token":"{{access}}","refresh_token":"{{refresh}}","expires_in":86400,"created_at":{{Time.Now.ToUnixTimeSeconds()}}}""";
}
