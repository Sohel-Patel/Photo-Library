using Serilog.Events;

namespace PhotoLibrary.Server.Logging;

/// <summary>
/// How important the one log line per HTTP request is. One page load of the web app fetches about 30
/// files (_framework/*.wasm, css, ...); at Information level they would fill the log and hide the API
/// lines. So web app files that load fine are logged at Debug level only.
/// </summary>
public static class RequestLogLevel
{
    /// <summary>For <c>UseSerilogRequestLogging(options =&gt; options.GetLevel = ...)</c>.</summary>
    public static LogEventLevel Choose(HttpContext context, double elapsedMilliseconds, Exception? error) =>
        Choose(context.Request.Path, context.Response.StatusCode, error is not null);

    /// <param name="path">The request path, for example "/_framework/dotnet.wasm" or "/api/v1/assets".</param>
    /// <param name="statusCode">The answer's status code.</param>
    /// <param name="failed">True if the request ended with an exception.</param>
    public static LogEventLevel Choose(PathString path, int statusCode, bool failed)
    {
        if (failed || statusCode >= 500)
        {
            return LogEventLevel.Error; // the same as Serilog's default rule
        }

        var isWebAppFile = !path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);

        // A web app file that is missing (404) stays at Information: it can point to a broken install.
        return isWebAppFile && statusCode < 400 ? LogEventLevel.Debug : LogEventLevel.Information;
    }
}
