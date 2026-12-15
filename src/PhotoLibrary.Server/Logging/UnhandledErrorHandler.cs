using Microsoft.AspNetCore.Diagnostics;

namespace PhotoLibrary.Server.Logging;

/// <summary>
/// Every request that ends with an exception the code did not expect gets a 500 answer AND one error line in the log WITH that exception
/// (its type, message and stack), so a 500 is never silent (gate 3.9c, check 2.7: a 500 with no reason in the log).
/// <para>
/// A request the CLIENT gave up on (its time limit, a closed tab) is not a server error: it gets no answer (the connection is closed) and the
/// log says 499 ("client closed request"), see <see cref="UnhandledErrorSetup.UsePhotoLibraryErrorHandling"/>. Before, such a request was logged
/// as "responded 500" with no exception (found in check 2.7: the check asks "are you up?" with a 2 s limit while the server is still busy starting).
/// </para>
/// </summary>
public sealed partial class UnhandledErrorHandler(ILogger<UnhandledErrorHandler> logger) : IExceptionHandler
{
    /// <summary>The words of the 500 answer. No details of the error: they are in the log, not for whoever sent the request.</summary>
    public const string Title = "Something went wrong on the server. The details are in the server's log.";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        LogUnhandled(logger, exception, httpContext.Request.Method, httpContext.Request.Path);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: Title).ExecuteAsync(httpContext);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled error in {RequestMethod} {RequestPath}: answered 500")]
    private static partial void LogUnhandled(ILogger logger, Exception exception, string requestMethod, PathString requestPath);
}

public static class UnhandledErrorSetup
{
    /// <summary>"Client closed request": the log's status for a request the client gave up on (nginx's number, also ASP.NET's).</summary>
    public const int ClientClosedRequest = 499;

    /// <summary>Registers <see cref="UnhandledErrorHandler"/>. Call next to <c>AddPhotoLibraryLogging</c>.</summary>
    public static IServiceCollection AddPhotoLibraryErrorHandling(this IServiceCollection services) =>
        services.AddExceptionHandler<UnhandledErrorHandler>();

    /// <summary>
    /// Call right AFTER <c>UseSerilogRequestLogging</c>, so the request line shows the real answer (500, or 499 for a request the client gave
    /// up on) and the handler's own line holds the exception.
    /// </summary>
    public static WebApplication UsePhotoLibraryErrorHandling(this WebApplication app)
    {
        // The handler above always answers. This fallback is only there because the middleware needs one of the two.
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = context =>
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return Task.CompletedTask;
            },
        });

        // A request the client gave up on gets NO answer: nobody waits for one. The connection is closed and the log says 499. (ASP.NET's
        // own handling would send a 499 answer, and a client in the same process, like the tests' backup engine that was told to stop,
        // would then read "499" as the server's answer instead of seeing its own stop.)
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = ClientClosedRequest;
                }

                context.Abort();
            }
        });
        return app;
    }
}
