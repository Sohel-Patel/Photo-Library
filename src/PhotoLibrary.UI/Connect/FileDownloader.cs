using System.Net;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>The phone's Downloads folder (task 5.4f). The Android part is <c>AndroidDownloadsFolder</c>.</summary>
public interface IDownloadsFolder
{
    /// <summary>The free room on the phone, or null when Android does not say it.</summary>
    long? FreeBytes { get; }

    /// <summary>Starts a new file. Nobody sees it before <see cref="IDownloadFile.FinishAsync"/>.</summary>
    Task<IDownloadFile> CreateAsync(string fileName, CancellationToken cancellationToken);
}

/// <summary>A file that is being written. Disposing it without <see cref="FinishAsync"/> removes it: a half file never stays.</summary>
public interface IDownloadFile : IAsyncDisposable
{
    Stream Content { get; }

    /// <summary>The file is complete: show it in Downloads. Gives its name there ("photo (1).jpg" when "photo.jpg" was there already).</summary>
    Task<string> FinishAsync();
}

/// <summary>What happened to a download.</summary>
public enum DownloadResult
{
    /// <summary>The whole file is in Downloads.</summary>
    Saved,

    /// <summary>Nothing is in Downloads. <see cref="DownloadOutcome.Message"/> says why.</summary>
    NotSaved,
}

/// <param name="FileName">The name in Downloads (only when saved).</param>
/// <param name="Message">A sentence for the person (only when not saved).</param>
public sealed record DownloadOutcome(DownloadResult Result, string? FileName, string? Message)
{
    public bool Saved => Result == DownloadResult.Saved;
}

/// <summary>The words about a download.</summary>
public static class DownloadTexts
{
    public const string NotAFile = "This file cannot be downloaded.";
    public const string NotSent = "The server did not send this file. Close it, open it again and try once more.";
    public const string Stopped = "The download stopped before the end. Nothing was saved. Try again.";
    public const string CannotSave = "The phone could not save this file. Nothing was saved.";

    public static string Saving(string fileName) => $"Saving {fileName} to Downloads. Keep the app open.";

    public static string Saved(string fileName) => $"Saved {fileName} in Downloads.";

    public static string NoRoom(long bytes) => $"There is not enough room on this phone for this file ({Admin.AdminTexts.Size(bytes)}). Nothing was saved.";
}

/// <summary>
/// Download of an original in the phone app (tasks 3.3c and 5.4f). A link in a WebView does nothing, so the app loads the file itself. Until task 5.4f
/// Android's own download service did it, but that service cannot check our server's key.
/// <para>
/// The request goes through the app's handler chain like every photo on the page: the saved address, the key, the home-network rule, "who are you?",
/// no redirects. The checks here come before it, because they have better words: the link must be a file of the server, and every download asks the
/// server again who it is. The signed link carries no token. The file is streamed in small pieces, also a video of 4 GB.
/// </para>
/// </summary>
/// <param name="server">An HttpClient on the app's chain, with the placeholder base address and no login.</param>
public sealed class FileDownloader(
    ServerConnection connection, HomeNetwork home, ServerTrust trust, HttpClient server, IDownloadsFolder downloads, TimeProvider time)
{
    /// <summary>One piece. Never more of the file than this is in memory.</summary>
    public const int PieceSize = 80 * 1024;

    /// <summary>So long may no byte come before the download counts as stopped.</summary>
    public static readonly TimeSpan NoProgressLimit = TimeSpan.FromSeconds(60);

    private const string AppOrigin = "https://" + FileRequestRules.AppHost;

    /// <param name="appLink">The link as the page has it: <c>/api/v1/files/&lt;id&gt;/original?u=&amp;v=&amp;exp=&amp;sig=</c>, no host.</param>
    /// <param name="fileName">The name the server says the file has (cleaned here).</param>
    /// <param name="cancellationToken">Ends the questions before the download. Once the file comes, it is saved to its end, also when the viewer is
    /// closed meanwhile.</param>
    public async Task<DownloadOutcome> DownloadAsync(string appLink, string? fileName, CancellationToken cancellationToken)
    {
        var saved = connection.Current;
        if (saved is null)
        {
            return NotSaved("No server has been chosen yet.");
        }

        if (!Uri.TryCreate(AppOrigin + appLink, UriKind.Absolute, out var link)
            || !appLink.StartsWith('/')
            || FileRequestRules.Decide("GET", link) != FileRequestDecision.ServeFile)
        {
            return NotSaved(DownloadTexts.NotAFile);
        }

        switch (await home.CheckAsync(saved.Address, cancellationToken))
        {
            case HomeNetworkAnswer.NotHomeNetwork:
                return NotSaved(HomeNetwork.PlainHttpMessage);
            case HomeNetworkAnswer.CannotFindName:
                return NotSaved(ConnectTexts.CannotReach(saved.Address));
        }

        trust.Reset(); // forget the yes of a moment ago: this download asks the server itself
        switch (await trust.VerifyAsync(cancellationToken))
        {
            case TrustAnswer.DifferentServer:
                return NotSaved(ConnectTexts.NotTheServerYouLoggedInTo(saved.Address));
            case TrustAnswer.CannotReach:
                return NotSaved(ConnectTexts.CannotReach(saved.Address));
        }

        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, FileRequestRules.PathAndQueryForServer(link));
            response = await server.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (DifferentServerException)
        {
            return NotSaved(ConnectTexts.NotTheServerYouLoggedInTo(saved.Address)); // nothing was sent to it
        }
        catch (HttpRequestException)
        {
            return NotSaved(ConnectTexts.CannotReach(saved.Address));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NotSaved(ConnectTexts.CannotReach(saved.Address)); // the time limit
        }

        var name = DownloadFileName.Clean(fileName);
        return await Task.Run(() => SaveAsync(response, name), CancellationToken.None); // never on the thread of the screen
    }

    private async Task<DownloadOutcome> SaveAsync(HttpResponseMessage response, string name)
    {
        using var answer = response;

        // Without a length nobody could say afterwards whether the file is complete.
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not { } size)
        {
            return NotSaved(DownloadTexts.NotSent);
        }

        if (downloads.FreeBytes < size)
        {
            return NotSaved(DownloadTexts.NoRoom(size));
        }

        IDownloadFile file;
        try
        {
            file = await downloads.CreateAsync(name, CancellationToken.None);
        }
        catch (Exception)
        {
            return NotSaved(DownloadTexts.CannotSave); // Android refused, in whatever way
        }

        await using (file)
        {
            var missing = size;
            var piece = new byte[PieceSize];
            try
            {
                using var noProgress = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
                await using var body = await response.Content.ReadAsStreamAsync(CancellationToken.None);
                while (true)
                {
                    noProgress.CancelAfter(NoProgressLimit);
                    var count = await body.ReadAsync(piece, noProgress.Token);
                    if (count == 0)
                    {
                        break;
                    }

                    try
                    {
                        await file.Content.WriteAsync(piece.AsMemory(0, count), CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // Somebody else (the camera) can fill the phone while the file comes.
                        return NotSaved(downloads.FreeBytes < missing ? DownloadTexts.NoRoom(size) : DownloadTexts.CannotSave);
                    }

                    missing -= count;
                }
            }
            catch (Exception)
            {
                return NotSaved(DownloadTexts.Stopped); // the network ended: every platform has its own exception for it
            }

            if (missing != 0)
            {
                return NotSaved(DownloadTexts.Stopped);
            }

            try
            {
                return new DownloadOutcome(DownloadResult.Saved, await file.FinishAsync(), null);
            }
            catch (Exception)
            {
                return NotSaved(DownloadTexts.CannotSave);
            }
        }
    }

    private static DownloadOutcome NotSaved(string message) => new(DownloadResult.NotSaved, null, message);
}
