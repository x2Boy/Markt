using System.Text;
using Markt.Trakt;
using Xunit;

public sealed class RecordingStream : Stream
{
    public List<byte[]> Writes { get; } = new();
    public byte[] ToRead { get; set; } = Array.Empty<byte>();
    public int Flushes { get; private set; }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { Writes.Add(buffer.ToArray()); return ValueTask.CompletedTask; }
    public override void Write(byte[] buffer, int offset, int count) => Writes.Add(buffer.AsSpan(offset, count).ToArray());
    public override Task FlushAsync(CancellationToken ct) { Flushes++; return Task.CompletedTask; }
    public override void Flush() => Flushes++;
    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = Math.Min(count, ToRead.Length);
        Array.Copy(ToRead, 0, buffer, offset, n);
        return n;
    }
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

public class SniSplittingStreamTests
{
    private static byte[] Hello(string host)
    {
        var list = new List<byte> { 0x16, 0x03, 0x01, 0x00, 0x40 };
        list.AddRange(Enumerable.Range(1, 20).Select(i => (byte)i));
        list.AddRange(Encoding.ASCII.GetBytes(host));
        list.AddRange(Enumerable.Repeat((byte)7, 12));
        return list.ToArray();
    }

    private static bool Contains(byte[] data, string host) => data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(host)) >= 0;

    [Fact]
    public async Task First_write_is_cut_through_the_host_name_and_arrives_complete()
    {
        var inner = new RecordingStream();
        var s = new SniSplittingStream(inner, "api.trakt.tv", TimeSpan.Zero);
        var hello = Hello("api.trakt.tv");

        await s.WriteAsync(hello);

        Assert.True(inner.Writes.Count >= 3);
        Assert.Equal(hello, inner.Writes.SelectMany(w => w).ToArray());              // nothing lost or reordered
        Assert.All(inner.Writes, w => Assert.False(Contains(w, "api.trakt.tv")));    // the name never travels in one piece
        Assert.True(inner.Flushes >= 2);                                             // pieces are pushed out separately
    }

    [Fact]
    public async Task Later_writes_pass_through_untouched()
    {
        var inner = new RecordingStream();
        var s = new SniSplittingStream(inner, "api.trakt.tv", TimeSpan.Zero);
        await s.WriteAsync(Hello("api.trakt.tv"));
        var before = inner.Writes.Count;

        await s.WriteAsync(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17 });

        Assert.Equal(before + 1, inner.Writes.Count);
        Assert.Equal(17, inner.Writes[^1].Length);
    }

    [Fact]
    public async Task Data_that_is_not_a_tls_handshake_is_not_split()
    {
        var inner = new RecordingStream();
        var s = new SniSplittingStream(inner, "api.trakt.tv", TimeSpan.Zero);
        var data = Encoding.ASCII.GetBytes("GET / HTTP/1.1 api.trakt.tv ....");
        await s.WriteAsync(data);
        Assert.Single(inner.Writes);
        Assert.Equal(data, inner.Writes[0]);
    }

    [Fact]
    public void Reads_are_forwarded()
    {
        var inner = new RecordingStream { ToRead = new byte[] { 9, 8, 7 } };
        var s = new SniSplittingStream(inner, "x.example", TimeSpan.Zero);
        var buf = new byte[3];
        Assert.Equal(3, s.Read(buf, 0, 3));
        Assert.Equal(new byte[] { 9, 8, 7 }, buf);
    }
}

public class BypassOptionTests
{
    [Fact]
    public void Splitting_alone_is_accepted_but_not_together_with_a_proxy()
    {
        TraktHttp.CreateClient(new TraktOptions("x") { BypassSniFilter = true }).Dispose();
        Assert.Throws<ArgumentException>(() =>
            TraktHttp.CreateClient(new TraktOptions("x") { BypassSniFilter = true, ProxyUrl = "socks5://127.0.0.1:1080" }));
    }

    [Fact]
    public void Setting_is_carried_into_the_options()
    {
        Assert.True(new TraktSettings("id").ToOptions().BypassSniFilter);                          // on by default for now
        Assert.False(new TraktSettings("id", BypassSni: false).ToOptions().BypassSniFilter);        // can be switched off
        Assert.False(new TraktSettings("id", ProxyUrl: "socks5://127.0.0.1:1080").ToOptions().BypassSniFilter); // a proxy replaces it
    }
}

public class AutoSplitHandlerTests
{
    private static HttpRequestException Cut() => new("cut", new System.Security.Authentication.AuthenticationException("handshake"));

    private static HttpClient Client(AutoSplitHandler h) => new(h) { BaseAddress = new Uri("https://api.trakt.tv/") };

    [Fact]
    public async Task Falls_back_to_the_split_connection_when_the_handshake_is_cut_and_remembers_the_host()
    {
        var normal = new FakeHandler();
        var split = new FakeHandler();
        normal.EnqueueThrow(Cut());
        split.Enqueue(System.Net.HttpStatusCode.OK, "[]");
        split.Enqueue(System.Net.HttpStatusCode.OK, "[]");
        var auto = new AutoSplitHandler(normal, split);
        using var http = Client(auto);

        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.GetAsync("search/movie?query=a")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.GetAsync("search/movie?query=b")).StatusCode);

        Assert.Single(normal.Requests);                 // the normal path was tried only once
        Assert.Equal(2, split.Requests.Count);
        Assert.Contains("api.trakt.tv", auto.HostsNeedingSplit);
    }

    [Fact]
    public async Task A_host_that_works_normally_stays_on_the_normal_path()
    {
        var normal = new FakeHandler();
        var split = new FakeHandler();
        normal.Enqueue(System.Net.HttpStatusCode.OK, "[]");
        normal.Enqueue(System.Net.HttpStatusCode.OK, "[]");
        using var http = Client(new AutoSplitHandler(normal, split));
        await http.GetAsync("a");
        await http.GetAsync("b");
        Assert.Equal(2, normal.Requests.Count);
        Assert.Empty(split.Requests);
    }

    [Theory]
    [InlineData(System.Net.Sockets.SocketError.HostNotFound)]
    [InlineData(System.Net.Sockets.SocketError.ConnectionRefused)]
    public async Task Failures_that_are_not_a_cut_handshake_are_not_retried(System.Net.Sockets.SocketError error)
    {
        var normal = new FakeHandler();
        var split = new FakeHandler();
        normal.EnqueueThrow(new HttpRequestException("x", new System.Net.Sockets.SocketException((int)error)));
        using var http = Client(new AutoSplitHandler(normal, split));
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("a"));
        Assert.Empty(split.Requests);
    }

    [Fact]
    public async Task A_connection_reset_counts_as_a_cut_handshake()
    {
        var normal = new FakeHandler();
        var split = new FakeHandler();
        normal.EnqueueThrow(new HttpRequestException("x", new IOException("reset",
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset))));
        split.Enqueue(System.Net.HttpStatusCode.OK, "[]");
        using var http = Client(new AutoSplitHandler(normal, split));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.GetAsync("a")).StatusCode);
    }

    [Fact]
    public async Task If_the_split_attempt_fails_too_the_host_is_not_remembered()
    {
        var normal = new FakeHandler();
        var split = new FakeHandler();
        normal.EnqueueThrow(Cut());
        split.EnqueueThrow(Cut());
        var auto = new AutoSplitHandler(normal, split);
        using var http = Client(auto);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("a"));
        Assert.Empty(auto.HostsNeedingSplit);
    }
}

public class AutoOptionTests
{
    [Fact]
    public void Auto_mode_wins_over_always_and_yields_to_a_proxy()
    {
        var auto = new TraktSettings("id", BypassSni: true, BypassAuto: true).ToOptions();
        Assert.True(auto.BypassAuto);
        Assert.False(auto.BypassSniFilter);
        Assert.False(new TraktSettings("id", ProxyUrl: "socks5://127.0.0.1:1080", BypassAuto: true).ToOptions().BypassAuto);
    }

    [Fact]
    public void Auto_mode_cannot_be_combined_with_a_proxy_directly()
    {
        TraktHttp.CreateClient(new TraktOptions("x") { BypassAuto = true }).Dispose();
        Assert.Throws<ArgumentException>(() =>
            TraktHttp.CreateClient(new TraktOptions("x") { BypassAuto = true, ProxyUrl = "socks5://127.0.0.1:1080" }));
    }
}

