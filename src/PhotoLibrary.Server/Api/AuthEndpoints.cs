using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;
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

        // "Forgot password?" with the admin's recovery code (task 4.10). No login: the code is the proof. Its own limit per address.
        auth.MapPost("/recover", RecoverAsync).AllowAnonymous().RequireRateLimiting(AuthRateLimits.RecoverPolicy);

        // Any logged-in account, the admin too.
        auth.MapGet("/me", MeAsync).RequireAuthorization(AccessPolicies.AnyAccount);
        auth.MapPost("/logout", LogoutAsync).RequireAuthorization(AccessPolicies.AnyAccount); // it says which device logs out
        auth.MapPost("/password", ChangePasswordAsync).RequireAuthorization(AccessPolicies.AnyAccount)
            .RequireRateLimiting(AuthRateLimits.LoginPolicy); // a wrong current password counts like a wrong password at login
    }

    /// <summary>204: the device in the access token is logged out (its refresh token no longer works).</summary>
    private static async Task<NoContent> LogoutAsync(ClaimsPrincipal user, LoginService login, CancellationToken cancellationToken)
    {
        await login.LogoutAsync(Guid.Parse(user.FindFirstValue(AuthClaims.DeviceId)!), cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// 200 with tokens, or 401: wrong password, unknown user and locked account all look the same.
    /// After a RIGHT password: 403 with the reason <see cref="AuthReasons.AdminNotOnPhone"/> (the admin on the phone app) or
    /// <see cref="AuthReasons.AccountDisabled"/> (turned off). No device and no token are made for a refusal.
    /// </summary>
    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> LoginAsync(
        LoginRequest request, LoginService login, CancellationToken cancellationToken)
    {
        var result = await login.LoginAsync(request, cancellationToken);
        return result.Refusal switch
        {
            AuthRefusal.None => TypedResults.Ok(result.Tokens!),
            AuthRefusal.AdminNotOnPhone => Refused(StatusCodes.Status403Forbidden,
                "This is the admin account. It is only for running the server on a computer. Log in with your own family account, or ask for an invite.",
                AuthReasons.AdminNotOnPhone),
            AuthRefusal.AccountDisabled => Refused(StatusCodes.Status403Forbidden, AuthSetup.AccountDisabledTitle, AuthReasons.AccountDisabled),
            _ => Refused(StatusCodes.Status401Unauthorized, "Wrong user name or password, or the account is locked for a while.", reason: null),
        };
    }

    /// <summary>200 with a new token pair, or 401: the app must ask the user to log in again (reason AccountDisabled when the account is off).</summary>
    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> RefreshAsync(
        RefreshRequest request, LoginService login, CancellationToken cancellationToken)
    {
        var result = await login.RefreshAsync(request, cancellationToken);
        return result.Refusal switch
        {
            AuthRefusal.None => TypedResults.Ok(result.Tokens!),
            AuthRefusal.AccountDisabled => Refused(StatusCodes.Status401Unauthorized, AuthSetup.AccountDisabledTitle, AuthReasons.AccountDisabled),
            _ => Refused(StatusCodes.Status401Unauthorized, "The refresh token is not valid. Please log in again.", reason: null),
        };
    }

    /// <summary>
    /// 204: my own password is changed and my OTHER phones and browsers are signed out (this one stays logged in).
    /// 400 with the field and the words: the current password is not right (it counts toward the lockout), or the new one is too short.
    /// </summary>
    private static async Task<Results<NoContent, ValidationProblem>> ChangePasswordAsync(
        ChangePasswordRequest request, ClaimsPrincipal user, PasswordService passwords, CancellationToken cancellationToken)
    {
        var result = await passwords.ChangeOwnAsync(
            Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!),
            Guid.Parse(user.FindFirstValue(AuthClaims.DeviceId)!),
            request,
            cancellationToken);
        return result.FieldErrors is { } errors ? TypedResults.ValidationProblem(errors) : TypedResults.NoContent();
    }

    /// <summary>
    /// 200 with the NEW recovery code: the admin password is set and every admin login is signed out. 400 with the field <c>newPassword</c>:
    /// the new password is not accepted (the code is NOT used up). 400 with <see cref="RecoveryTexts.NotRight"/>: one answer for every other refusal.
    /// </summary>
    private static async Task<Results<Ok<RecoverResponse>, ValidationProblem, ProblemHttpResult>> RecoverAsync(
        RecoverRequest request, HttpContext http, RecoveryCodeService recovery, CancellationToken cancellationToken)
    {
        var address = http.Connection.RemoteIpAddress;
        var client = address is null ? "unknown" : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        var result = await recovery.RecoverAsync(request, client, cancellationToken);
        if (result.FieldErrors is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return result.NewCode is { } code
            ? TypedResults.Ok(new RecoverResponse(code))
            : TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: RecoveryTexts.NotRight);
    }

    private static async Task<Ok<CurrentUserResponse>> MeAsync(ClaimsPrincipal user, PhotoLibraryDbContext db, CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);
        var role = user.FindFirstValue(AuthClaims.Role)!;
        var quota = role == Roles.User
            ? await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.QuotaBytes).SingleOrDefaultAsync(cancellationToken)
            : null; // the admin has no library, so no limit to show
        return TypedResults.Ok(new CurrentUserResponse(
            userId,
            user.FindFirstValue(AuthClaims.UserName)!,
            role,
            Guid.Parse(user.FindFirstValue(AuthClaims.DeviceId)!))
        {
            QuotaBytes = quota,
        });
    }

    private static ProblemHttpResult Refused(int status, string title, string? reason) =>
        TypedResults.Problem(
            statusCode: status,
            title: title,
            extensions: reason is null ? null : new Dictionary<string, object?> { [AuthReasons.FieldName] = reason });
}
