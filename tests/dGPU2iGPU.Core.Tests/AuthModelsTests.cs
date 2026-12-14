using dGPU2iGPU.Core;

namespace dGPU2iGPU.Core.Tests;

public class AuthModelsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static StoredAuth Paid(
        DateTimeOffset? expiresAt = null,
        DateTimeOffset? checkedAtUtc = null,
        string plan = "paid",
        string token = "token-value") =>
        new(
            Token: token,
            Email: "user@example.com",
            UserId: "user123",
            Plan: plan,
            ExpiresAt: expiresAt,
            ServerUrl: "https://auth.example.com",
            CheckedAtUtc: checkedAtUtc ?? Now);

    [Fact]
    public void LifetimePaid_WithinGrace_IsValid()
    {
        var auth = Paid(checkedAtUtc: Now.AddDays(-29));

        Assert.True(auth.IsPaidValid(Now));
    }

    [Fact]
    public void PaidFutureExpiry_WithinGrace_IsValid()
    {
        var auth = Paid(expiresAt: Now.AddDays(10));

        Assert.True(auth.IsPaidValid(Now));
    }

    [Fact]
    public void PaidPastExpiry_IsInvalid_EvenWithinGrace()
    {
        var auth = Paid(expiresAt: Now.AddMinutes(-1), checkedAtUtc: Now);

        Assert.False(auth.IsPaidValid(Now));
    }

    [Fact]
    public void FreePlan_IsInvalid()
    {
        var auth = Paid(plan: "free");

        Assert.False(auth.IsPaidValid(Now));
    }

    [Fact]
    public void PaidBeyondGrace_IsInvalid()
    {
        var auth = Paid(checkedAtUtc: Now.AddDays(-31));

        Assert.False(auth.IsPaidValid(Now));
    }

    [Fact]
    public void PaidExactlyAtGraceBoundary_IsValid()
    {
        var auth = Paid(checkedAtUtc: Now.AddDays(-30));

        Assert.True(auth.IsPaidValid(Now));
    }

    [Fact]
    public void MissingToken_IsInvalid()
    {
        var auth = Paid(token: "");

        Assert.False(auth.IsSignedIn);
        Assert.False(auth.IsPaidValid(Now));
    }

    [Fact]
    public void PlanMatch_IsCaseInsensitive()
    {
        var auth = Paid(plan: "PAID");

        Assert.True(auth.IsPaidValid(Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://auth.example.com")]
    [InlineData("http://127.0.0.1:18090")]
    public void AuthServerUrl_ValidValues_PassValidation(string url)
    {
        var config = new AppConfig { AuthServerUrl = url };

        Assert.DoesNotContain(config.Validate(), e => e.Contains("authServerUrl"));
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://auth.example.com")]
    [InlineData("auth.example.com")]
    public void AuthServerUrl_InvalidValues_FailValidation(string url)
    {
        var config = new AppConfig { AuthServerUrl = url };

        Assert.Contains(config.Validate(), e => e.Contains("authServerUrl"));
    }

    [Fact]
    public void DefaultAuthServerUrl_IsSet()
    {
        var config = new AppConfig();

        Assert.Equal("https://auth.ferociious.com", config.AuthServerUrl);
        Assert.Empty(config.Validate());
    }

    [Fact]
    public void MemoryTokenStore_RoundTrips()
    {
        var store = new MemoryTokenStore();
        Assert.Null(store.Load());

        var auth = Paid();
        store.Save(auth);
        Assert.Equal(auth, store.Load());

        store.Clear();
        Assert.Null(store.Load());
    }
}
