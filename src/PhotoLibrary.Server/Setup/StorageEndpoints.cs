using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Setup;

/// <summary>
/// The endpoints of setup mode (no storage folder yet). All work without login: nobody can log in before setup.
/// Every other /api address answers 503 in setup mode (see WebAppSetup).
/// </summary>
internal static class SetupModeEndpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/server/info", () => TypedResults.Ok(
            new ServerInfoResponse(AppVersion.ProductName, AppVersion.Short, SetupDone: false, StorageReady: false, HttpsOnly: true)));

        api.MapGet("/setup/state", (IOptions<PhotoLibraryOptions> options, IOptions<AuthOptions> auth) =>
            TypedResults.Ok(new SetupStateResponse(
                StorageRoot: null,
                Storage: null,
                options.Value.MaxStorageGb,
                auth.Value.MinPasswordLength,
                Environment.MachineName)));

        api.MapGet("/setup/drives", (StorageChoiceService storage) =>
            TypedResults.Ok(new DrivesResponse([.. storage.ListDrives().Select(SetupMapping.ToResponse)])));

        api.MapPost("/setup/check-folder", (FolderCheckRequest request, StorageChoiceService storage) =>
            TypedResults.Ok(storage.Check(request.Path).ToResponse()));

        api.MapPost("/setup/storage", ChooseAsync);
    }

    /// <summary>
    /// 202: folders made and config written; the server restarts right after this answer.
    /// 400: the folder cannot be used, or its warnings were not confirmed (errors under "path").
    /// 409: StorageRoot is set elsewhere, or a folder was already chosen.
    /// 500: the config file cannot be written.
    /// </summary>
    private static async Task<Results<Accepted<FolderCheckResponse>, ValidationProblem, ProblemHttpResult>> ChooseAsync(
        ChooseStorageRequest request,
        StorageChoiceService storage,
        ServerRestart restart,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var result = await storage.ChooseAsync(request, cancellationToken);
        switch (result.Outcome)
        {
            case StorageChoiceOutcome.Chosen:
                // Stop only after the answer was sent, so the web app knows it worked and starts waiting.
                httpContext.Response.OnCompleted(() =>
                {
                    restart.StopNow();
                    return Task.CompletedTask;
                });
                return TypedResults.Accepted((string?)null, result.Report!.ToResponse());

            case StorageChoiceOutcome.Invalid:
            case StorageChoiceOutcome.NeedsConfirmation:
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["path"] = [result.Message] });

            case StorageChoiceOutcome.ConfigNotWritable:
                return TypedResults.Problem(statusCode: StatusCodes.Status500InternalServerError, title: result.Message);

            default: // SetElsewhere, AlreadyChosen
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
        }
    }
}

/// <summary>Turns the Core results into the shapes the apps receive.</summary>
internal static class SetupMapping
{
    public static FolderCheckResponse ToResponse(this StorageFolderReport report) => new(
        report.Path,
        report.CanUse,
        report.NeedsConfirmation,
        report.IsExistingLibrary,
        report.FreeBytes,
        report.TotalBytes,
        report.DriveKind?.ToString(),
        report.IsSystemDrive,
        report.SuggestedPath,
        [.. report.Issues.Select(issue => new FolderIssueResponse(issue.Code.ToString(), issue.Severity.ToString(), issue.Message))]);

    public static DriveResponse ToResponse(StorageDriveOption drive) => new(
        drive.RootPath,
        drive.Kind.ToString(),
        drive.TotalBytes,
        drive.FreeBytes,
        drive.IsSystemDrive,
        drive.SuggestedFolder,
        drive.IsRecommended);
}
