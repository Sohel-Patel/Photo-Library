using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Server.Admin;

namespace PhotoLibrary.Server.Api;

internal static class AdminEndpoints
{
    public static void Map(RouteGroupBuilder admin)
    {
        // Only admins (the group rule): this report covers every user's library.
        admin.MapGet("/library-report", LibraryReportAsync);
    }

    /// <summary>200 with counts and problems of the whole library. 401 without a login, 403 for a user who is not an admin.</summary>
    private static async Task<Ok<LibraryReportResponse>> LibraryReportAsync(
        LibraryReportService reports, CancellationToken cancellationToken) =>
        TypedResults.Ok(await reports.CreateAsync(cancellationToken));
}
