namespace PhotoLibrary.Contracts.Auth;

/// <summary>
/// Answer of login and refresh.
/// Send the access token with every request (<c>Authorization: Bearer ...</c>).
/// When it expires, send the refresh token to <c>/api/v1/auth/refresh</c> to get a new pair.
/// A refresh token works only once: always keep the newest one.
/// </summary>
public sealed record TokenResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresUtc,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresUtc);
