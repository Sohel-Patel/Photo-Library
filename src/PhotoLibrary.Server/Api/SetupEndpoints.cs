using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

internal static class SetupEndpoints
{
    public static void Map(RouteGroupBuilder api) =>
        api.MapPost("/setup", SetupAsync).AllowAnonymous(); // nobody can log in before setup

    /// <summary>
    /// 201: the first account was created and is an Admin.
    /// 400: bad user name or password (e.g. too short).
    /// 409: setup was already done.
    /// </summary>
    private static async Task<Results<Created, ValidationProblem, ProblemHttpResult>> SetupAsync(
        SetupRequest request, SetupService setup, CancellationToken cancellationToken)
    {
        var result = await setup.CreateFirstAdminAsync(request, cancellationToken);

        if (result.AlreadyDone)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Setup is already done.");
        }

        return result.Created ? TypedResults.Created() : TypedResults.ValidationProblem(result.Errors);
    }
}
