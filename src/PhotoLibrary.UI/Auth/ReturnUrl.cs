namespace PhotoLibrary.UI.Auth;

/// <summary>
/// The page to go back to after login ("/login?returnUrl=/albums"). Only a path on this server is allowed:
/// otherwise a link like "/login?returnUrl=https://evil.example" could send the person to another
/// website right after they typed their password (an "open redirect").
/// </summary>
public static class ReturnUrl
{
    public const string Home = "/";

    /// <summary>The path itself if it is a local path, otherwise "/".</summary>
    public static string MakeSafe(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl)
            || !returnUrl.StartsWith('/')        // "https://...", "evil.example", "javascript:..."
            || returnUrl.StartsWith("//", StringComparison.Ordinal)   // "//evil.example" is another website
            || returnUrl.StartsWith("/\\", StringComparison.Ordinal)  // browsers read "/\evil.example" like "//"
            || returnUrl.Any(char.IsControl))
        {
            return Home;
        }

        // The login page itself is not a useful place to go back to.
        return returnUrl.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ? Home : returnUrl;
    }
}
