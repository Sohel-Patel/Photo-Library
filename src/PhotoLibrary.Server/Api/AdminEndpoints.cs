using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Server.Admin;
using PhotoLibrary.Server.Networking;

namespace PhotoLibrary.Server.Api;

internal static class AdminEndpoints
{
    public static void Map(RouteGroupBuilder admin)
    {
        // Only admins (the group rule): this report covers every user's library.
        admin.MapGet("/library-report", LibraryReportAsync);

        // Only admins: the owner sets up the first phone. Also shown at the end of the setup wizard.
        admin.MapGet("/phone-addresses", (PhoneAddressService addresses) => TypedResults.Ok(addresses.Get()));

        // Only admins: invites for new family members (task 4.6b).
        InviteEndpoints.MapAdmin(admin.MapGroup("/invites"));

        // Only admins: the users page (task 4.6e).
        AdminUserEndpoints.Map(admin);

        // Only admins: which phones are encrypted, and the switch (task 5.4g).
        AdminEncryptionEndpoints.Map(admin);

        // Only admins: the admin's own recovery code (task 4.10).
        AdminRecoveryEndpoints.Map(admin);
    }

    /// <summary>200 with counts and problems of the whole library. 401 without a login, 403 for a user who is not an admin.</summary>
    private static async Task<Ok<LibraryReportResponse>> LibraryReportAsync(
        LibraryReportService reports, CancellationToken cancellationToken) =>
        TypedResults.Ok(await reports.CreateAsync(cancellationToken));
}
