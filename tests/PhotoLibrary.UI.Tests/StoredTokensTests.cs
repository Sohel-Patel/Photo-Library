using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>When the app should refresh: when 20 % of the access token's life is left, measured with the server's clock.</summary>
public sealed class StoredTokensTests
{
    private static readonly DateTimeOffset TenOClock = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private static TokenResponse TokensThatEndAt(DateTimeOffset accessExpires) =>
        new("access", accessExpires, "refresh", accessExpires.AddDays(90));

    [Fact]
    public void FifteenMinuteToken_IsRefreshedAfterTwelveMinutes()
    {
        var tokens = StoredTokens.From(TokensThatEndAt(TenOClock.AddMinutes(15)), serverNow: TenOClock, deviceNow: TenOClock);

        Assert.Equal(TenOClock.AddMinutes(12), tokens.RefreshAtUtc);
        Assert.Equal(TenOClock.AddMinutes(15), tokens.ExpiresAtUtc);
        Assert.False(tokens.NeedsRefresh(TenOClock.AddMinutes(11)));
        Assert.True(tokens.NeedsRefresh(TenOClock.AddMinutes(12)));
    }

    [Fact]
    public void OneMinuteToken_IsRefreshedAfter48Seconds()
    {
        var tokens = StoredTokens.From(TokensThatEndAt(TenOClock.AddMinutes(1)), serverNow: TenOClock, deviceNow: TenOClock);

        Assert.Equal(TenOClock.AddSeconds(48), tokens.RefreshAtUtc);
    }

    [Fact]
    public void PcClockTenMinutesBehind_StillRefreshesAfterTwelveMinutes()
    {
        var pcNow = TenOClock.AddMinutes(-10); // the PC thinks it is 09:50; the server knows it is 10:00

        var tokens = StoredTokens.From(TokensThatEndAt(TenOClock.AddMinutes(15)), serverNow: TenOClock, deviceNow: pcNow);

        Assert.Equal(pcNow.AddMinutes(12), tokens.RefreshAtUtc); // 12 minutes from now, on the PC's clock
        Assert.Equal(pcNow.AddMinutes(15), tokens.ExpiresAtUtc);
    }

    [Fact]
    public void PcClockTenMinutesAhead_DoesNotRefreshAtOnce()
    {
        var pcNow = TenOClock.AddMinutes(10); // without the server's Date header the token would look 5 minutes long

        var tokens = StoredTokens.From(TokensThatEndAt(TenOClock.AddMinutes(15)), serverNow: TenOClock, deviceNow: pcNow);

        Assert.False(tokens.NeedsRefresh(pcNow.AddMinutes(11)));
        Assert.True(tokens.NeedsRefresh(pcNow.AddMinutes(12)));
    }

    [Fact]
    public void NoDateHeader_UsesTheDeviceClock()
    {
        var tokens = StoredTokens.From(TokensThatEndAt(TenOClock.AddMinutes(15)), serverNow: null, deviceNow: TenOClock);

        Assert.Equal(TenOClock.AddMinutes(12), tokens.RefreshAtUtc);
    }

    [Fact]
    public void PrintingTheTokens_DoesNotShowThem()
    {
        var answer = new TokenResponse("secret-access", TenOClock.AddMinutes(15), "secret-refresh", TenOClock.AddDays(90));
        var tokens = StoredTokens.From(answer, TenOClock, TenOClock);

        Assert.DoesNotContain("secret", tokens.ToString(), StringComparison.Ordinal);
    }
}
