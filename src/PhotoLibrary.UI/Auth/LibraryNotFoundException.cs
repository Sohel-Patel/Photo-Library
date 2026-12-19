using System.Net;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// <c>server/info</c> answered 503: the server runs, but it did not open its library folder (the disk is not connected, or
/// it is another library; task 4.2b). It IS an <see cref="HttpRequestException"/> (status 503), so every caller that only
/// asks "did the server answer well?" treats it as "the server is off". The web page's start gate looks for this type to
/// show the reason.
/// </summary>
public sealed class LibraryNotFoundException(LibraryNotFoundResponse? details)
    : HttpRequestException("The server is running, but it cannot find its photo library.", inner: null, HttpStatusCode.ServiceUnavailable)
{
    /// <summary>The words for the page. Null when the 503 had no reason in its body (then it is only "cannot reach").</summary>
    public LibraryNotFoundResponse? Details { get; } = details;
}
