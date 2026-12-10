using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;

namespace PhotoLibrary.Server.Api;

internal static class AuthEndpoints
{
    public static void Map(RouteGroupBuilder auth)
    {
        // Too many tries from one network address get 429 (see AuthRateLimits). The lockout of the account is separate.
        auth.MapPost("/login", LoginAsync).AllowAnonymous().RequireRateLimiting(AuthRateLimits.LoginPolicy);
        auth.MapPost("/refresh", RefreshAsync).AllowAnonymous();
        auth.MapGet("/me", Me); // needs a valid access token (the group rule)
        auth.MapPost("/logout", LogoutAsync); // needs a valid access token: it says which device logs out
    }

    /// <summary>204: the device in the access token is logged out (its refresh token no longer works).</summary>
    private static async Task<NoContent> LogoutAsync(ClaimsPrincipal user, LoginService login, CancellationToken cancellationToken)
    {
        await login.LogoutAsync(Guid.Parse(user.FindFirstValue(AuthClaims.DeviceId)!), cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>200 with tokens, or 401. Wrong password, unknown user and locked account all look the same.</summary>
    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> LoginAsync(
        LoginRequest request, LoginService login, CancellationToken cancellationToken)
    {
        var tokens = await login.LoginAsync(request, cancellationToken);
        return tokens is null
            ? Unauthorized("Wrong user name or password, or the account is locked for a while.")
            : TypedResults.Ok(tokens);
    }

    /// <summary>200 with a new token pair, or 401: the app must ask the user to log in again.</summary>
    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> RefreshAsync(
        RefreshRequest request, LoginService login, CancellationToken cancellationToken)
    {
        var tokens = await login.RefreshAsync(request, cancellationToken);
        return tokens is null
            ? Unauthorized("The refresh token is not valid. Please log in again.")
            : TypedResults.Ok(tokens);
    }

    private static Ok<CurrentUserResponse> Me(ClaimsPrincipal user) =>
        TypedResults.Ok(new CurrentUserResponse(
            Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!),
            user.FindFirstValue(AuthClaims.UserName)!,
            user.FindFirstValue(AuthClaims.Role)!,
            Guid.Parse(user.FindFirstValue(AuthClaims.DeviceId)!)));

    private static ProblemHttpResult Unauthorized(string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: title);
}
