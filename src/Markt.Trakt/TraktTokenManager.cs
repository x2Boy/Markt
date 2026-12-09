namespace Markt.Trakt;

/// <summary>
/// Hands out a valid access token, refreshing it shortly before it expires. Trakt rotates the refresh token
/// on every refresh, so the new pair is saved immediately and only one refresh runs at a time.
/// If a refresh fails for network reasons while the current token is still valid, the current token is used.
/// </summary>
public sealed class TraktTokenManager(ITokenStore store, TraktAuthClient auth, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TimeSpan RefreshMargin { get; init; } = TimeSpan.FromHours(6);

    public async Task<string> GetAccessTokenAsync(CancellationToken ct = default, bool forceRefresh = false)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var token = await store.LoadAsync(ct) ?? throw new NotSignedInException();
            var now = _time.GetUtcNow();
            var stillValid = token.ExpiresAt > now;

            if (!forceRefresh && token.ExpiresAt - now > RefreshMargin) return token.AccessToken;

            try
            {
                var fresh = await auth.RefreshAsync(token.RefreshToken, ct);
                await store.SaveAsync(fresh, ct);
                return fresh.AccessToken;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TraktApiException
                                       && !ct.IsCancellationRequested && stillValid && !forceRefresh)
            {
                return token.AccessToken; // refresh is only precautionary: keep going with the valid token
            }
            catch (ReauthenticationRequiredException) when (stillValid && !forceRefresh)
            {
                return token.AccessToken;
            }
        }
        finally { _gate.Release(); }
    }
}
