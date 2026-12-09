using System.Net;
using System.Net.Http.Json;

namespace Markt.Trakt;

public sealed record DeviceCodeInfo(string DeviceCode, string UserCode, string VerificationUrl, TimeSpan ExpiresIn, TimeSpan Interval);
public sealed record DevicePollResult(DevicePollStatus Status, TraktToken? Token = null);

/// <summary>
/// Trakt device-code sign-in. Since 2026-10-01 new Trakt apps have no client secret: only the Client ID is sent.
/// Nothing but the Client ID, the device code and (on refresh) the refresh token ever goes to auth.trakt.tv.
/// </summary>
public sealed class TraktAuthClient(HttpClient http, TraktOptions options, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<DeviceCodeInfo> RequestDeviceCodeAsync(CancellationToken ct = default)
    {
        using var resp = await PostAsync("oauth/device/code", new { ClientId = options.ClientId }, ct);
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode);
        var dto = await resp.Content.ReadFromJsonAsync<DeviceCodeDto>(Json.Options, ct)
                  ?? throw new TraktApiException((int)resp.StatusCode);
        return new DeviceCodeInfo(dto.DeviceCode, dto.UserCode, dto.VerificationUrl,
            TimeSpan.FromSeconds(dto.ExpiresIn), TimeSpan.FromSeconds(Math.Max(1, dto.Interval)));
    }

    public async Task<DevicePollResult> PollOnceAsync(string deviceCode, CancellationToken ct = default)
    {
        using var resp = await PostAsync("oauth/device/token", new { Code = deviceCode, ClientId = options.ClientId }, ct);
        switch ((int)resp.StatusCode)
        {
            case 200:
                var dto = await resp.Content.ReadFromJsonAsync<TokenDto>(Json.Options, ct);
                return dto is null ? new DevicePollResult(DevicePollStatus.Error)
                                   : new DevicePollResult(DevicePollStatus.Authorized, ToToken(dto));
            case 400: return new DevicePollResult(DevicePollStatus.Pending);
            case 404: return new DevicePollResult(DevicePollStatus.InvalidCode);
            case 409: return new DevicePollResult(DevicePollStatus.AlreadyUsed);
            case 410: return new DevicePollResult(DevicePollStatus.Expired);
            case 418: return new DevicePollResult(DevicePollStatus.Denied);
            case 429: return new DevicePollResult(DevicePollStatus.SlowDown);
            default: return new DevicePollResult(DevicePollStatus.Error);
        }
    }

    /// <summary>Shows the code via <paramref name="showCode"/>, then polls until approved, denied or expired.</summary>
    public async Task<TraktToken> AuthorizeAsync(
        Func<DeviceCodeInfo, Task> showCode,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        CancellationToken ct = default)
    {
        delay ??= (t, c) => Task.Delay(t, c);
        var code = await RequestDeviceCodeAsync(ct);
        await showCode(code);

        var interval = code.Interval;
        var deadline = _time.GetUtcNow() + code.ExpiresIn;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_time.GetUtcNow() >= deadline) throw new TraktAuthException(DevicePollStatus.Expired);
            await delay(interval, ct);

            var r = await PollOnceAsync(code.DeviceCode, ct);
            switch (r.Status)
            {
                case DevicePollStatus.Authorized: return r.Token!;
                case DevicePollStatus.Pending: break;
                case DevicePollStatus.SlowDown: interval += TimeSpan.FromSeconds(5); break;
                default: throw new TraktAuthException(r.Status);
            }
        }
    }

    public async Task<TraktToken> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        using var resp = await PostAsync("oauth/token", new
        {
            RefreshToken = refreshToken,
            ClientId = options.ClientId,
            RedirectUri = options.RedirectUri,
            GrantType = "refresh_token",
        }, ct);

        if (resp.StatusCode == HttpStatusCode.OK)
        {
            var dto = await resp.Content.ReadFromJsonAsync<TokenDto>(Json.Options, ct);
            if (dto is not null) return ToToken(dto);
        }
        if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ReauthenticationRequiredException();
        throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);
    }

    public async Task RevokeAsync(string accessToken, CancellationToken ct = default)
    {
        using var resp = await PostAsync("oauth/revoke", new { Token = accessToken, ClientId = options.ClientId }, ct);
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode);
    }

    private TraktToken ToToken(TokenDto d)
    {
        var created = d.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(d.CreatedAt) : _time.GetUtcNow();
        return new TraktToken(d.AccessToken, d.RefreshToken, created.AddSeconds(d.ExpiresIn));
    }

    private Task<HttpResponseMessage> PostAsync(string path, object body, CancellationToken ct) =>
        http.PostAsync(new Uri(options.AuthBase, path), JsonContent.Create(body, body.GetType(), null, Json.Options), ct);
}
