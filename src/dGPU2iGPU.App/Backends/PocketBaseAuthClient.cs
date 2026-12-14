using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using dGPU2iGPU.Core;

namespace dGPU2iGPU.App.Backends;

/// <summary>
/// PocketBase REST client for sign-in and entitlement reads. The server is
/// self-hosted (see server/ and docs/POCKETBASE-UPGRADES.md); the client only
/// uses the stable auth and record endpoints.
/// </summary>
public sealed class PocketBaseAuthClient : IAuthClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<StoredAuth> SignInAsync(
        string serverUrl, string email, string password, CancellationToken cancellationToken = default)
    {
        var baseUrl = Normalize(serverUrl);
        var (token, userId, signedInEmail) = await AuthenticateAsync(baseUrl, email, password, cancellationToken)
            .ConfigureAwait(false);
        return await FetchSnapshotAsync(baseUrl, token, signedInEmail, userId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<StoredAuth> RegisterAsync(
        string serverUrl, string email, string password, CancellationToken cancellationToken = default)
    {
        var baseUrl = Normalize(serverUrl);
        using var response = await Http.PostAsJsonAsync(
            $"{baseUrl}/api/collections/users/records",
            new { email, password, passwordConfirm = password },
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"Could not create account: {ServerMessage(body, response.StatusCode)}");
        }

        return await SignInAsync(baseUrl, email, password, cancellationToken).ConfigureAwait(false);
    }

    public Task<StoredAuth> RefreshAsync(
        string serverUrl, StoredAuth current, CancellationToken cancellationToken = default)
    {
        var baseUrl = Normalize(serverUrl);
        return FetchSnapshotAsync(baseUrl, current.Token, current.Email, current.UserId, cancellationToken);
    }

    private static async Task<(string Token, string UserId, string Email)> AuthenticateAsync(
        string baseUrl, string email, string password, CancellationToken cancellationToken)
    {
        using var response = await Http.PostAsJsonAsync(
            $"{baseUrl}/api/collections/users/auth-with-password",
            new { identity = email, password },
            cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Sign-in failed: {ServerMessage(body, response.StatusCode)}");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var token = root.GetProperty("token").GetString() ?? "";
        var record = root.GetProperty("record");
        var userId = record.GetProperty("id").GetString() ?? "";
        var signedInEmail = record.TryGetProperty("email", out var emailProp)
            ? emailProp.GetString() ?? email
            : email;
        return (token, userId, signedInEmail);
    }

    private static async Task<StoredAuth> FetchSnapshotAsync(
        string baseUrl, string token, string email, string userId, CancellationToken cancellationToken)
    {
        var filter = Uri.EscapeDataString($"(user=\"{userId}\")");
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"{baseUrl}/api/collections/entitlements/records?filter={filter}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if ((int)response.StatusCode is 401 or 403)
        {
            throw new AuthUnauthorizedException(
                $"Server rejected the saved sign-in (HTTP {(int)response.StatusCode}).");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Could not read entitlement (HTTP {(int)response.StatusCode}): {ServerMessage(body, response.StatusCode)}");
        }

        var plan = "free";
        DateTimeOffset? expiresAt = null;
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("items", out var items)
            && items.GetArrayLength() > 0)
        {
            var row = items[0];
            if (row.TryGetProperty("plan", out var planProp))
            {
                plan = planProp.GetString() ?? plan;
            }

            if (row.TryGetProperty("expiresAt", out var expiryProp))
            {
                expiresAt = ParseServerDate(expiryProp.GetString());
            }
        }

        return new StoredAuth(
            Token: token,
            Email: email,
            UserId: userId,
            Plan: plan,
            ExpiresAt: expiresAt,
            ServerUrl: baseUrl,
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    private static string Normalize(string serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            throw new InvalidOperationException("Sign-in is not configured: authServerUrl is empty in config.");
        }

        return serverUrl.Trim().TrimEnd('/');
    }

    private static string ServerMessage(string body, System.Net.HttpStatusCode status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var message)
                && message.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (JsonException)
        {
            // Fall through to the status line.
        }

        return $"HTTP {(int)status} {status}.";
    }

    private static DateTimeOffset? ParseServerDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        const DateTimeStyles styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out var parsed))
        {
            return parsed;
        }

        var withT = text.Replace(' ', 'T');
        return DateTimeOffset.TryParse(withT, CultureInfo.InvariantCulture, styles, out var retry)
            ? retry
            : null;
    }
}
