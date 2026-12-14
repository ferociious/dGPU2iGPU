using dGPU2iGPU.Core;

namespace dGPU2iGPU.App.Auth;

/// <summary>
/// Owns the current sign-in snapshot for the running app. Refresh failures
/// from network problems keep the cached snapshot (offline grace); a server
/// rejection clears the sign-in. Save failures propagate to the caller.
/// </summary>
public sealed class AuthService
{
    private readonly ITokenStore _store;
    private readonly IAuthClient _client;
    private readonly ISwitchLog _log;
    private readonly Func<DateTimeOffset> _utcNow;

    public AuthService(
        ITokenStore store,
        IAuthClient client,
        ISwitchLog? log = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _store = store;
        _client = client;
        _log = log ?? NullSwitchLog.Instance;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public StoredAuth? Current { get; private set; }

    public event Action? Changed;

    public bool IsSignedIn => Current?.IsSignedIn ?? false;

    public bool IsPaidValid => Current?.IsPaidValid(_utcNow()) ?? false;

    public void Load()
    {
        Current = _store.Load();
        if (Current is { IsSignedIn: true })
        {
            _log.Info($"Saved sign-in loaded for {Current.Email} (plan {Current.Plan}).");
        }

        Changed?.Invoke();
    }

    public async Task<StoredAuth> SignInAsync(
        string serverUrl, string email, string password, CancellationToken cancellationToken = default)
    {
        var auth = await _client.SignInAsync(serverUrl, email, password, cancellationToken)
            .ConfigureAwait(false);
        Apply(auth);
        _log.Info($"Signed in as {auth.Email} (plan {auth.Plan}).");
        return auth;
    }

    public async Task<StoredAuth> RegisterAsync(
        string serverUrl, string email, string password, CancellationToken cancellationToken = default)
    {
        var auth = await _client.RegisterAsync(serverUrl, email, password, cancellationToken)
            .ConfigureAwait(false);
        Apply(auth);
        _log.Info($"Account created and signed in as {auth.Email} (plan {auth.Plan}).");
        return auth;
    }

    public void SignOut()
    {
        _store.Clear();
        Current = null;
        _log.Info("Signed out; saved sign-in cleared.");
        Changed?.Invoke();
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var current = Current;
        if (current is not { IsSignedIn: true })
        {
            return;
        }

        try
        {
            var fresh = await _client.RefreshAsync(current.ServerUrl, current, cancellationToken)
                .ConfigureAwait(false);
            Apply(fresh);
        }
        catch (AuthUnauthorizedException ex)
        {
            _log.Warn($"Saved sign-in was rejected by the server: {ex.Message}");
            SignOut();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.Warn($"Sign-in refresh failed (keeping saved session): {ex.Message}");
        }
    }

    private void Apply(StoredAuth auth)
    {
        _store.Save(auth);
        Current = auth;
        Changed?.Invoke();
    }
}
