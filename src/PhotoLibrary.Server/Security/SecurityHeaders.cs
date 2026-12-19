namespace PhotoLibrary.Server.Security;

/// <summary>
/// Task 4.3a: the browser safety headers on EVERY answer of the server (web app files, API answers, file links,
/// the setup wizard and the "library not found" page). The policy is one string, in one place.
/// </summary>
public static class SecurityHeaders
{
    public const string ContentSecurityPolicyName = "Content-Security-Policy";

    /// <summary>
    /// What the web app may do. Everything it needs comes from the server's own address ('self'):
    /// <list type="bullet">
    /// <item><c>script-src 'self' 'wasm-unsafe-eval'</c>: only our own script files. 'wasm-unsafe-eval' only lets the browser
    /// compile WebAssembly (Blazor needs it); it does NOT allow eval() or inline scripts.</item>
    /// <item><c>style-src 'self' 'unsafe-inline'</c>: Blazor writes <c>style</c> attributes (the grid heights). This is the one
    /// loosened rule, for styles only; scripts stay strict.</item>
    /// <item><c>img-src 'self' data: blob:</c>: thumbnails and previews (same address), the QR code (a data: image), zoomed pictures (blob:).</item>
    /// <item><c>media-src 'self' blob:</c>: video playback.</item>
    /// <item><c>connect-src 'self'</c>: API calls, tus uploads and downloads go to the same address only.</item>
    /// <item><c>object-src 'none'</c>, <c>base-uri 'self'</c>, <c>form-action 'self'</c>, <c>frame-ancestors 'none'</c>: no plug-ins,
    /// no changed base address, no form sent elsewhere, and no other site can put the page in a frame.</item>
    /// </list>
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self' 'wasm-unsafe-eval'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data: blob:; " +
        "media-src 'self' blob:; " +
        "connect-src 'self'; " +
        "font-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    /// <summary>Call first, so even an error answer carries the headers.</summary>
    public static WebApplication UsePhotoLibrarySecurityHeaders(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            // Set before the answer starts; an indexer write replaces any value and cannot fail on a duplicate.
            var headers = context.Response.Headers;
            headers[ContentSecurityPolicyName] = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            await next(context);
        });
        return app;
    }
}
