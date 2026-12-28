using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Setup;

namespace PhotoLibrary.Server.Api;

/// <summary>The setup endpoints of normal mode (the storage folder is known). All work without login.</summary>
internal static class SetupEndpoints
{
    private const string StorageAlreadyChosen = "The storage folder is already chosen. It can only be changed in the config file.";

    public static void Map(RouteGroupBuilder api)
    {
        var setup = api.MapGroup("/setup").AllowAnonymous(); // nobody can log in before setup

        setup.MapPost("", SetupAsync);
        setup.MapGet("/state", GetStateAsync);

        // The storage step belongs to setup mode only. Here the folder is already in use.
        setup.MapGet("/drives", AlreadyChosen);
        setup.MapPost("/check-folder", AlreadyChosen);
        setup.MapPost("/storage", AlreadyChosen);
    }

    /// <summary>
    /// 201: the first account was created and is an Admin. The body holds its first recovery code (task 4.10), shown once.
    /// 400: bad user name or password (e.g. too short).
    /// 409: setup was already done.
    /// </summary>
    private static async Task<Results<Created<SetupResponse>, ValidationProblem, ProblemHttpResult>> SetupAsync(
        SetupRequest request, SetupService setup, CancellationToken cancellationToken)
    {
        var result = await setup.CreateFirstAdminAsync(request, cancellationToken);

        if (result.AlreadyDone)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Setup is already done.");
        }

        return result.Created ? TypedResults.Created((string?)null, new SetupResponse(result.RecoveryCode!)) : TypedResults.ValidationProblem(result.Errors);
    }

    /// <summary>200 with what the wizard needs (the storage folder and its free space), or 409 when setup is done.</summary>
    private static async Task<Results<Ok<SetupStateResponse>, ProblemHttpResult>> GetStateAsync(
        UserManager<AppUser> users,
        StorageLayout layout,
        StorageChoiceService storage,
        IOptions<PhotoLibraryOptions> options,
        IOptions<AuthOptions> auth,
        CancellationToken cancellationToken)
    {
        if (await users.Users.AnyAsync(cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Setup is already done.");
        }

        return TypedResults.Ok(new SetupStateResponse(
            layout.Root,
            storage.Check(layout.Root).ToResponse(),
            options.Value.MaxStorageGb,
            auth.Value.MinPasswordLength,
            Environment.MachineName));
    }

    private static ProblemHttpResult AlreadyChosen() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: StorageAlreadyChosen);
}
