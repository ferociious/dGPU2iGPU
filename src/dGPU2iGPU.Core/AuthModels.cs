namespace dGPU2iGPU.Core;

/// <summary>
/// Cached sign-in state: the server token plus the last entitlement snapshot
/// fetched with it. Stored protected (DPAPI) by the app; the free tier never
/// needs this file to exist.
/// </summary>
public sealed record StoredAuth(
    string Token,
    string Email,
    string UserId,
    string Plan,
    DateTimeOffset? ExpiresAt,
    string ServerUrl,
    DateTimeOffset CheckedAtUtc)
{
    /// <summary>How long a paid entitlement stays trusted without a fresh server check.</summary>
    public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromDays(30);

    public bool IsSignedIn => !string.IsNullOrWhiteSpace(Token);

    /// <summary>
    /// Paid access is valid when the plan is paid, the subscription has not
    /// expired, and the snapshot was checked within the grace period. A lapsed
    /// subscription loses access at once; grace only covers server outages.
    /// </summary>
    public bool IsPaidValid(DateTimeOffset now) => IsPaidValid(now, DefaultGracePeriod);

    public bool IsPaidValid(DateTimeOffset now, TimeSpan gracePeriod)
    {
        if (!IsSignedIn)
        {
            return false;
        }

        if (!string.Equals(Plan, "paid", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (ExpiresAt is { } expiry && expiry <= now)
        {
            return false;
        }

        return now - CheckedAtUtc <= gracePeriod;
    }
}

/// <summary>The server rejected the stored token (signed out, expired, or disabled).</summary>
public sealed class AuthUnauthorizedException : InvalidOperationException
{
    public AuthUnauthorizedException(string message)
        : base(message)
    {
    }
}
