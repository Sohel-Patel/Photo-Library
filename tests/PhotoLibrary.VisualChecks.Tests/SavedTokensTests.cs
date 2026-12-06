using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Reading the token pair that the web app keeps in localStorage.</summary>
public sealed class SavedTokensTests
{
    private static string Json(string refreshAt, string expiresAt) => $$"""
        {"AccessToken":"secret-access","RefreshToken":"secret-refresh","RefreshAtUtc":"{{refreshAt}}","ExpiresAtUtc":"{{expiresAt}}"}
        """;

    [Fact]
    public void SavedTokens_RefreshTokenIsRead()
    {
        var ok = SavedTokens.TryParse(Json("2026-12-06T10:12:00+00:00", "2026-12-06T10:15:00+00:00"), out var tokens);

        Assert.True(ok);
        Assert.Equal("secret-refresh", tokens!.RefreshToken);
        Assert.Equal("secret-access", tokens.AccessToken);
    }

    [Fact]
    public void SavedTokens_LifetimeIsFiveTimesTheLast20Percent_ForAFifteenMinuteToken()
    {
        SavedTokens.TryParse(Json("2026-12-06T10:12:00+00:00", "2026-12-06T10:15:00+00:00"), out var tokens);

        Assert.Equal(TimeSpan.FromMinutes(15), tokens!.Lifetime);
    }

    [Fact]
    public void SavedTokens_LifetimeIsFiveTimesTheLast20Percent_ForAOneMinuteToken()
    {
        SavedTokens.TryParse(Json("2026-12-06T10:00:48+00:00", "2026-12-06T10:01:00+00:00"), out var tokens);

        Assert.Equal(TimeSpan.FromMinutes(1), tokens!.Lifetime);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("""{"AccessToken":"","RefreshToken":"","RefreshAtUtc":"2026-12-06T10:00:00+00:00","ExpiresAtUtc":"2026-12-06T10:01:00+00:00"}""")]
    public void SavedTokens_BrokenOrEmptyValue_IsNotRead(string? json)
    {
        Assert.False(SavedTokens.TryParse(json, out var tokens));
        Assert.Null(tokens);
    }

    [Fact]
    public void SavedTokens_RefreshMomentAfterTheEnd_IsNotRead()
    {
        Assert.False(SavedTokens.TryParse(Json("2026-12-06T10:20:00+00:00", "2026-12-06T10:15:00+00:00"), out _));
    }

    [Fact]
    public void SavedTokens_PrintingThem_ShowsNoTokens()
    {
        SavedTokens.TryParse(Json("2026-12-06T10:12:00+00:00", "2026-12-06T10:15:00+00:00"), out var tokens);

        Assert.DoesNotContain("secret", $"{tokens}", StringComparison.Ordinal);
    }
}
