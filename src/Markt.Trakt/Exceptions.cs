namespace Markt.Trakt;

public enum DevicePollStatus { Pending, Authorized, Denied, Expired, InvalidCode, AlreadyUsed, SlowDown, Error }

/// <summary>Messages never contain tokens or response bodies.</summary>
public sealed class TraktApiException(int statusCode, TimeSpan? retryAfter = null)
    : Exception($"Trakt returned HTTP {statusCode}.")
{
    public int StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed class TraktAuthException(DevicePollStatus status)
    : Exception($"Trakt sign-in did not complete: {status}.")
{
    public DevicePollStatus Status { get; } = status;
}

public sealed class NotSignedInException() : Exception("Not signed in to Trakt.");

/// <summary>The refresh token was rejected: the user has to sign in again (device code).</summary>
public sealed class ReauthenticationRequiredException() : Exception("Trakt sign-in has expired; please sign in again.");
