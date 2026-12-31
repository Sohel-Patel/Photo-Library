using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Setup;
using Serilog;

namespace PhotoLibrary.Server.Library;

/// <summary>What the "library not found" mode shows right now (the decision, and the words made from it).</summary>
public sealed record LibraryProblemSnapshot(LibraryIdentityDecision Decision, LibraryProblemText Text);

/// <summary>
/// The state of the "library not found" mode (task 4.2b): which folder and library the server looks for, and why it did
/// not open it. The 30-second check updates it, so the page always shows the latest reason.
/// </summary>
public sealed class LibraryProblemState
{
    private volatile LibraryProblemSnapshot _current;

    public LibraryProblemState(string storageRoot, string? configuredId, int recheckSeconds, LibraryCheckResult first)
    {
        StorageRoot = storageRoot;
        ConfiguredId = configuredId;
        RecheckSeconds = recheckSeconds;
        _current = Snapshot(first);
    }

    public string StorageRoot { get; }

    /// <summary>The library id of the config file; null or empty if the config has none.</summary>
    public string? ConfiguredId { get; }

    public int RecheckSeconds { get; }

    public LibraryProblemSnapshot Current => _current;

    /// <summary>Takes a newer result. Returns true when the reason is a different one than before.</summary>
    public bool Update(LibraryCheckResult result)
    {
        var next = Snapshot(result);
        var changed = next.Decision.Answer != _current.Decision.Answer;
        _current = next;
        return changed;
    }

    public LibraryNotFoundResponse ToResponse()
    {
        var text = _current.Text;
        return new(text.Reason, text.Headline, text.Explanation, text.Steps, StorageRoot, RecheckSeconds);
    }

    private LibraryProblemSnapshot Snapshot(LibraryCheckResult result) =>
        new(result.Decision, LibraryProblemTexts.Describe(result.Decision, result.Facts, StorageRoot, RecheckSeconds));
}

/// <summary>
/// "Library not found" mode (task 4.2b, owner's answer Q1). The server runs, but it opens no library, makes no database,
/// no folder and no file in the storage folder. The only API answer is <c>server/info</c>: 503 with the reason. The web
/// page shows the words; the phone app sees a 503 and shows "Server is off".
/// </summary>
public static class LibraryNotFoundMode
{
    public const string Title = "Library not found";

    public static IServiceCollection AddPhotoLibraryLibraryNotFoundMode(this IServiceCollection services, LibraryProblemState state)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(state);
        services.AddHostedService<LibraryRecheckHostedService>();
        return services;
    }

    public static void Map(WebApplication app)
    {
        // 503 (not 200 with ServerId = null): the phone app must see "the server is off", never "this is another server".
        app.MapGet("/api/v1/server/info", IResult (LibraryProblemState state, HttpContext http) =>
        {
            http.Response.Headers.RetryAfter = state.RecheckSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // The folder and the steps are for the server PC. From the network, over plain HTTP, only "not working now" (task 5.4).
            if (PlainHttpGuard.IsPlainFromTheNetwork(http))
            {
                return TypedResults.Problem(title: Title, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return TypedResults.Json(state.ToResponse(), statusCode: StatusCodes.Status503ServiceUnavailable);
        });
    }
}

/// <summary>
/// Looks at the library folder again every <see cref="PhotoLibraryOptions.LibraryRecheckSeconds"/> seconds (30 by default).
/// It only reads. When the right library is back, it asks for the same restart the setup wizard uses: the host stops, a new
/// one reads everything again and starts in normal mode (in-process; as a Windows service the service manager starts it again).
/// </summary>
internal sealed class LibraryRecheckHostedService(
    LibraryProblemState state, ServerRestart restart, IOptions<PhotoLibraryOptions> options, TimeProvider time)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var log = Serilog.Log.Logger; // the start-up logger: it also writes the file in %ProgramData% of the Windows service
        var every = TimeSpan.FromSeconds(options.Value.LibraryRecheckSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, time, stoppingToken);
                var result = await LibraryStartCheck.EvaluateAsync(state.StorageRoot, state.ConfiguredId, stoppingToken);

                if (!result.Decision.IsRefusal)
                {
                    log.Information("Library check: {Answer}. {Message} The library is back: the server starts normally now", result.Decision.Answer, result.Decision.Message);
                    if (restart.TryMark())
                    {
                        restart.StopNow();
                    }

                    return;
                }

                if (state.Update(result))
                {
                    LibraryStartCheck.LogRefusal(log, result.Decision, firstTime: true); // a new reason is news
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A folder that cannot be looked at this time must not end the server: try again next time.
                log.Warning(ex, "The library check failed. The server tries again in {Seconds} seconds", every.TotalSeconds);
            }
        }
    }
}
