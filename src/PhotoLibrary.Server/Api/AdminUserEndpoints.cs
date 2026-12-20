using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Server.Admin;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

/// <summary>
/// The admin's users page (task 4.6e): <c>/admin/users*</c> and <c>/admin/overview</c>. The group rule of <c>/admin</c>
/// (role Admin) applies, so a member or nobody gets 403 / 401. Turning an account off or on and signing it out call
/// <see cref="AccountStateService"/>; the rest is <see cref="UserAdminService"/>. No answer holds a file name, a path or a photo.
/// </summary>
internal static class AdminUserEndpoints
{
    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/overview", OverviewAsync);

        var users = admin.MapGroup("/users");
        users.MapGet("", ListAsync);
        users.MapPut("/{id:guid}/quota", SetQuotaAsync);
        users.MapPost("/{id:guid}/disable", DisableAsync);
        users.MapPost("/{id:guid}/enable", EnableAsync);
        users.MapPost("/{id:guid}/password", ResetPasswordAsync);
        users.MapPost("/{id:guid}/sign-out", SignOutAsync);
        users.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static string? AdminName(ClaimsPrincipal user) => user.FindFirstValue(AuthClaims.UserName);

    private static async Task<Ok<IReadOnlyList<AdminUserItem>>> ListAsync(UserAdminService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ListAsync(cancellationToken));

    private static async Task<Ok<AdminOverviewResponse>> OverviewAsync(UserAdminService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.OverviewAsync(cancellationToken));

    /// <summary>204, or 404 for an unknown id and for the admin's own account.</summary>
    private static async Task<Results<NoContent, NotFound>> SetQuotaAsync(
        Guid id, SetQuotaRequest request, ClaimsPrincipal user, UserAdminService service, CancellationToken cancellationToken) =>
        await service.SetQuotaAsync(id, request.QuotaBytes, AdminName(user), cancellationToken) == UserAdminOutcome.Done
            ? TypedResults.NoContent()
            : TypedResults.NotFound();

    private static async Task<Results<NoContent, NotFound>> DisableAsync(
        Guid id, ClaimsPrincipal user, AccountStateService accounts, CancellationToken cancellationToken) =>
        await accounts.DisableAsync(id, AdminName(user), cancellationToken) == AccountStateService.Outcome.Done
            ? TypedResults.NoContent()
            : TypedResults.NotFound();

    private static async Task<Results<NoContent, NotFound>> EnableAsync(
        Guid id, ClaimsPrincipal user, AccountStateService accounts, CancellationToken cancellationToken) =>
        await accounts.EnableAsync(id, AdminName(user), cancellationToken) == AccountStateService.Outcome.Done
            ? TypedResults.NoContent()
            : TypedResults.NotFound();

    /// <summary>204, 400 with the words when the new password is not accepted, or 404.</summary>
    private static async Task<Results<NoContent, ValidationProblem, NotFound>> ResetPasswordAsync(
        Guid id, ResetPasswordRequest request, ClaimsPrincipal user, UserAdminService service, CancellationToken cancellationToken)
    {
        var result = await service.ResetPasswordAsync(id, request.NewPassword, AdminName(user), cancellationToken);
        return result.Outcome switch
        {
            UserAdminOutcome.Done => TypedResults.NoContent(),
            UserAdminOutcome.PasswordRefused => TypedResults.ValidationProblem(result.FieldErrors!),
            _ => TypedResults.NotFound(),
        };
    }

    /// <summary>200 with the number of phones that were signed out, or 404.</summary>
    private static async Task<Results<Ok<SignOutResponse>, NotFound>> SignOutAsync(
        Guid id, ClaimsPrincipal user, AccountStateService accounts, CancellationToken cancellationToken) =>
        await accounts.SignOutAllAsync(id, AdminName(user), cancellationToken) is { } phones
            ? TypedResults.Ok(new SignOutResponse(phones))
            : TypedResults.NotFound();

    /// <summary>204, 404, or 409 with the reason when the member still has photos, videos or trash items.</summary>
    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, UserAdminService service, CancellationToken cancellationToken)
    {
        var result = await service.DeleteAsync(id, AdminName(user), cancellationToken);
        return result.Outcome switch
        {
            UserAdminOutcome.Done => TypedResults.NoContent(),
            UserAdminOutcome.DeleteBlocked => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message),
            _ => TypedResults.NotFound(),
        };
    }
}
