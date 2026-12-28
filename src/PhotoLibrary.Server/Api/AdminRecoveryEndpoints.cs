using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Admin.Recovery;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;

namespace PhotoLibrary.Server.Api;

/// <summary>The admin's own recovery code (task 4.10). Only admins (the rule of the <c>/admin</c> group).</summary>
internal static class AdminRecoveryEndpoints
{
    public const string WrongPasswordMessage = "The current password is not right.";

    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/recovery-code", GetStatusAsync);

        // A wrong current password counts like a wrong password at login, so it gets the login's limit too.
        admin.MapPost("/recovery-code", MakeAsync).RequireRateLimiting(AuthRateLimits.LoginPolicy);
    }

    /// <summary>200: is there a code, and since when (never the code).</summary>
    private static async Task<Ok<RecoveryCodeStatusResponse>> GetStatusAsync(
        ClaimsPrincipal user, RecoveryCodeService recovery, CancellationToken cancellationToken) =>
        TypedResults.Ok(await recovery.GetStatusAsync(Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!), cancellationToken));

    /// <summary>200 with the new code (shown once; the old one stopped working). 400 when the current password is not right or the account is locked.</summary>
    private static async Task<Results<Ok<MakeRecoveryCodeResponse>, ValidationProblem>> MakeAsync(
        MakeRecoveryCodeRequest request, ClaimsPrincipal user, RecoveryCodeService recovery, CancellationToken cancellationToken)
    {
        var result = await recovery.MakeNewAsync(Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!), request.CurrentPassword, cancellationToken);
        return result.Outcome switch
        {
            MakeCodeOutcome.Done => TypedResults.Ok(new MakeRecoveryCodeResponse(result.Code!)),
            MakeCodeOutcome.Locked => Problem(PasswordService.LockedMessage),
            _ => Problem(WrongPasswordMessage),
        };
    }

    private static ValidationProblem Problem(string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["currentPassword"] = [message] });
}
