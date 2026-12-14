namespace dGPU2iGPU.Core;

/// <summary>
/// Talks to the account server (PocketBase). Implementations throw
/// <see cref="AuthUnauthorizedException"/> when the server rejects the token;
/// network failures propagate as-is so callers can fall back to the cache.
/// </summary>
public interface IAuthClient
{
    /// <summary>Signs in with email and password and returns the fresh snapshot.</summary>
    Task<StoredAuth> SignInAsync(string serverUrl, string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Creates an account, then signs in and returns the fresh snapshot.</summary>
    Task<StoredAuth> RegisterAsync(string serverUrl, string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Re-reads the entitlement for a stored sign-in.</summary>
    Task<StoredAuth> RefreshAsync(string serverUrl, StoredAuth current, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists <see cref="StoredAuth"/> between runs. The app implementation
/// encrypts the token at rest; a missing or unreadable store loads as null
/// (signed out), never as an error, so the free tier always works.
/// </summary>
public interface ITokenStore
{
    StoredAuth? Load();

    void Save(StoredAuth auth);

    void Clear();
}

/// <summary>In-memory store for tests and one-shot runs.</summary>
public sealed class MemoryTokenStore : ITokenStore
{
    private StoredAuth? _current;

    public StoredAuth? Load() => _current;

    public void Save(StoredAuth auth) => _current = auth;

    public void Clear() => _current = null;
}
