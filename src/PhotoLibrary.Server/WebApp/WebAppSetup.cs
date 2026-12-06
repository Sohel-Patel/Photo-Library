namespace PhotoLibrary.Server.WebApp;

/// <summary>
/// Serves the Blazor WebAssembly web app (project PhotoLibrary.Web) from this server, at "/".
/// The files are read from the app's own folder and never written, so the StorageRoot rule still holds.
/// </summary>
public static class WebAppSetup
{
    /// <summary>Call after <c>MapPhotoLibraryApi</c>: the API endpoints always win over the web app.</summary>
    public static WebApplication MapPhotoLibraryWebApp(this WebApplication app)
    {
        // index.html, css and the _framework files (with the fingerprinted names that index.html asks for).
        app.MapStaticAssets();

        // An unknown API address must stay a clear 404 for the apps, not the web app's HTML page.
        app.MapFallback("/api/{**rest}", () => TypedResults.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "There is no such API endpoint."));

        // Every other address (/login, /setup-needed, ...) loads the web app; its router shows the right page.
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
