using PhotoLibrary.Server.Library;
using PhotoLibrary.Server.Setup;

namespace PhotoLibrary.Server.WebApp;

/// <summary>
/// Serves the Blazor WebAssembly web app (project PhotoLibrary.Web) from this server, at "/".
/// The files are read from the app's own folder and never written, so the StorageRoot rule still holds.
/// </summary>
public static class WebAppSetup
{
    public const string SetupNotFinished = "Setup is not finished: choose a storage folder first.";

    /// <summary>Call after the API endpoints: they always win over the web app.</summary>
    public static WebApplication MapPhotoLibraryWebApp(this WebApplication app, ServerMode mode)
    {
        // index.html, css and the _framework files (with the fingerprinted names that index.html asks for).
        app.MapStaticAssets();

        // An unknown API address must stay a clear answer for the apps, not the web app's HTML page.
        // In setup mode, most of the API does not exist yet: 503 "come back after setup".
        // In "library not found" mode (task 4.2b) the same: nothing but server/info exists, and it says why.
        app.MapFallback("/api/{**rest}", () => mode switch
        {
            { IsSetupMode: true } => TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: SetupNotFinished),
            { IsLibraryNotFound: true } => TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: LibraryNotFoundMode.Title),
            _ => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "There is no such API endpoint."),
        });

        // Every other address (/login, /setup, ...) loads the web app; its router shows the right page.
        // "no-cache": the browser must ask each time whether index.html changed, so after an update it loads
        // the new app (the other files have a fingerprint in their name and can be kept for a long time).
        app.MapFallbackToFile("index.html", new StaticFileOptions
        {
            OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = NoCache,
        });
        return app;
    }

    public const string NoCache = "no-cache";
}
