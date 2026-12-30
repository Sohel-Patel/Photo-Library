using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Server.Admin;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

/// <summary>Task 5.4g: the phones and their connections, the switch, and closing the "new security key" warning.</summary>
internal static class AdminEncryptionEndpoints
{
    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/encryption", ReadAsync);
        admin.MapPut("/encryption", SetAsync);
        admin.MapPost("/new-key-warning/close", CloseNewKeyWarningAsync);
    }

    private static async Task<Ok<EncryptionResponse>> ReadAsync(EncryptionAdminService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ReadAsync(cancellationToken));

    /// <summary>204, or 409 with the reason when it cannot be turned on now.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> SetAsync(
        SetEncryptedOnlyRequest request, HttpContext http, EncryptionAdminService service, CancellationToken cancellationToken) =>
        await service.SetAsync(request.OnlyEncrypted, http.Connection.RemoteIpAddress, http.User.FindFirstValue(AuthClaims.UserName), cancellationToken) is { } problem
            ? TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: problem)
            : TypedResults.NoContent();

    private static async Task<NoContent> CloseNewKeyWarningAsync(ClaimsPrincipal user, EncryptionAdminService service, CancellationToken cancellationToken)
    {
        await service.CloseNewKeyWarningAsync(user.FindFirstValue(AuthClaims.UserName), cancellationToken);
        return TypedResults.NoContent();
    }
}
