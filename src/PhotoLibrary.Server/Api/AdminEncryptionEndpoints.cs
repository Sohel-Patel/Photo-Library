using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Server.Admin;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

/// <summary>Task 5.4: the phones that still need the update, the address for other devices, and closing the "new security key" warning.</summary>
internal static class AdminEncryptionEndpoints
{
    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/encryption", ReadAsync);
        admin.MapPost("/new-key-warning/close", CloseNewKeyWarningAsync);
    }

    private static async Task<Ok<EncryptionResponse>> ReadAsync(EncryptionAdminService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.ReadAsync(cancellationToken));

    private static async Task<NoContent> CloseNewKeyWarningAsync(ClaimsPrincipal user, EncryptionAdminService service, CancellationToken cancellationToken)
    {
        await service.CloseNewKeyWarningAsync(user.FindFirstValue(AuthClaims.UserName), cancellationToken);
        return TypedResults.NoContent();
    }
}
