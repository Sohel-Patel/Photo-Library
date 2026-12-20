using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// Makes a new token pair for a device: a short access token (JWT) and a long refresh token.
/// </summary>
public sealed class TokenIssuer(
    SigningKey signingKey,
    IOptions<AuthOptions> options,
    TimeProvider time,
    PhotoLibraryDbContext db)
{
    private static readonly JsonWebTokenHandler TokenHandler = new();

    /// <summary>
    /// Makes the tokens. The refresh token is added to the database context but NOT saved:
    /// the caller saves it together with its other changes, so everything is saved or nothing.
    /// </summary>
    public TokenResponse Issue(AppUser user, string role, Guid deviceId)
    {
        var now = time.GetUtcNow();
        var accessExpires = now.AddMinutes(options.Value.AccessTokenMinutes);
        var refreshExpires = now.AddDays(options.Value.RefreshTokenDays);

        var accessToken = TokenHandler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = AuthClaims.Issuer,
            Audience = AuthClaims.Audience,
            Claims = new Dictionary<string, object>
            {
                [AuthClaims.UserId] = user.Id.ToString(),
                [AuthClaims.UserName] = user.UserName ?? "",
                [AuthClaims.Role] = role,
                [AuthClaims.DeviceId] = deviceId.ToString(),
                [AccountGate.EpochClaim] = AccountGate.EpochOf(user.SignedOutAtUtc).ToString(System.Globalization.CultureInfo.InvariantCulture), // see AccountGate
            },
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = accessExpires.UtcDateTime,
            SigningCredentials = new SigningCredentials(signingKey.SecurityKey, SecurityAlgorithms.HmacSha256),
        });

        var refreshToken = RefreshTokenGenerator.Create();
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            TokenHash = RefreshTokenGenerator.Hash(refreshToken), // never the token itself
            CreatedAtUtc = now.UtcDateTime,
            ExpiresUtc = refreshExpires.UtcDateTime,
        });

        return new TokenResponse(accessToken, accessExpires, refreshToken, refreshExpires);
    }
}
