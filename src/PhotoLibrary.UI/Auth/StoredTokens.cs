using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// The token pair as the app keeps it. The two times are on THIS device's clock, so a PC whose clock
/// is a few minutes wrong still refreshes at the right moment.
/// </summary>
/// <param name="AccessToken">Sent with every API request.</param>
/// <param name="RefreshToken">Works once: gives a new pair.</param>
/// <param name="RefreshAtUtc">From this moment, get a new pair first (when 20 % of the access token's life is left).</param>
/// <param name="ExpiresAtUtc">The moment the access token stops working.</param>
public sealed record StoredTokens(string AccessToken, string RefreshToken, DateTimeOffset RefreshAtUtc, DateTimeOffset ExpiresAtUtc)
{
    /// <summary>Refresh when this part of the access token's life is left: 20 % (3 of 15 minutes).</summary>
    public const double RefreshWhenLeft = 0.2;

    /// <summary>
    /// Makes the stored pair from a login or refresh answer.
    /// The token's lifetime is measured with the SERVER's clock (its expiry minus the answer's Date header),
    /// then added to THIS device's clock. Without a Date header the device clock is used for both.
    /// </summary>
    /// <param name="tokens">The answer of login or refresh.</param>
    /// <param name="serverNow">The answer's Date header, if there is one.</param>
    /// <param name="deviceNow">This device's clock when the answer arrived.</param>
    public static StoredTokens From(TokenResponse tokens, DateTimeOffset? serverNow, DateTimeOffset deviceNow)
    {
        var lifetime = tokens.AccessTokenExpiresUtc - (serverNow ?? deviceNow);
        if (lifetime <= TimeSpan.Zero)
        {
            lifetime = tokens.AccessTokenExpiresUtc - deviceNow; // a strange Date header: fall back
        }

        if (lifetime < TimeSpan.Zero)
        {
            lifetime = TimeSpan.Zero;
        }

        return new StoredTokens(
            tokens.AccessToken,
            tokens.RefreshToken,
            RefreshAtUtc: deviceNow + (lifetime * (1 - RefreshWhenLeft)),
            ExpiresAtUtc: deviceNow + lifetime);
    }

    /// <summary>True when the pair should be refreshed before the next request.</summary>
    public bool NeedsRefresh(DateTimeOffset deviceNow) => deviceNow >= RefreshAtUtc;

    /// <summary>Never show the tokens, for example in a log line.</summary>
    public override string ToString() => $"StoredTokens (hidden), refresh at {RefreshAtUtc:u}, expires at {ExpiresAtUtc:u}";
}
