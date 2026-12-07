namespace PhotoLibrary.UI.Connect;

/// <summary>Starts a download in the phone's Downloads folder. The phone app gives Android's DownloadManager.</summary>
public interface IDownloadStarter
{
    /// <summary>Hands the file to the system, which saves it as <paramref name="fileName"/> in Downloads and shows its own notification.</summary>
    void Start(Uri url, string fileName);
}

/// <summary>What happened to a download request.</summary>
public enum DownloadResult
{
    /// <summary>The system has the job. It saves the file by itself and shows its progress in a notification.</summary>
    Started,

    /// <summary>Nothing was started: the server could not be asked who it is, or it is not the chosen server, or the link or the
    /// address is not allowed. <see cref="DownloadOutcome.Message"/> says why.</summary>
    NotStarted,
}

/// <param name="Result">Started or not.</param>
/// <param name="FileName">The cleaned name the file is saved as (only when started).</param>
/// <param name="Message">A sentence for the person (only when not started).</param>
public sealed record DownloadOutcome(DownloadResult Result, string? FileName, string? Message)
{
    public bool Started => Result == DownloadResult.Started;
}

/// <summary>
/// Download of an original in the phone app (task 3.3c). A link in a WebView does nothing, and the system's DownloadManager
/// loads the signed link by itself, so it goes around the app's handler chain. Therefore this class repeats the guards of the
/// chain BEFORE it hands the link over, every time:
/// <list type="number">
/// <item>the link must be one that the app serves (<see cref="FileRequestRules"/>: a file of the server, nothing else);</item>
/// <item>the address must pass the home-network rule (plain http only on the home network);</item>
/// <item>the server at the saved address must say it is the chosen one (<see cref="ServerTrust"/>: one NEW question to
/// <c>server/info</c> for EVERY download, also when the last answer is only a moment old: the download goes around the chain, so it gets no
/// help from the answer the chain keeps). A different server gets no download
/// and nothing else: the person is told by <see cref="ServerTrust.DifferentServerFound"/>;</item>
/// <item>the file name is cleaned (<see cref="DownloadFileName"/>).</item>
/// </list>
/// The signed link carries no token, so nothing private goes to the DownloadManager.
/// </summary>
public sealed class FileDownloader(ServerConnection connection, HomeNetwork home, ServerTrust trust, IDownloadStarter starter)
{
    private const string AppOrigin = "https://" + FileRequestRules.AppHost;

    /// <param name="appLink">The link as the page has it: <c>/api/v1/files/&lt;id&gt;/original?u=&amp;v=&amp;exp=&amp;sig=</c>, no host.</param>
    /// <param name="fileName">The name the server says the file has (cleaned here).</param>
    public async Task<DownloadOutcome> DownloadAsync(string appLink, string? fileName, CancellationToken cancellationToken)
    {
        var saved = connection.Current;
        if (saved is null)
        {
            return NotStarted("No server has been chosen yet.");
        }

        if (!Uri.TryCreate(AppOrigin + appLink, UriKind.Absolute, out var link)
            || !appLink.StartsWith('/')
            || FileRequestRules.Decide("GET", link) != FileRequestDecision.ServeFile)
        {
            return NotStarted("This file cannot be downloaded.");
        }

        switch (await home.CheckAsync(saved.Address, cancellationToken))
        {
            case HomeNetworkAnswer.NotHomeNetwork:
                return NotStarted(HomeNetwork.PlainHttpMessage);
            case HomeNetworkAnswer.CannotFindName:
                return NotStarted(ConnectTexts.CannotReach(saved.Address));
        }

        trust.Reset(); // forget the yes of a moment ago: this download asks the server itself
        switch (await trust.VerifyAsync(cancellationToken))
        {
            case TrustAnswer.DifferentServer:
                return NotStarted(ConnectTexts.NotTheServerYouLoggedInTo(saved.Address));
            case TrustAnswer.CannotReach:
                return NotStarted(ConnectTexts.CannotReach(saved.Address));
        }

        var name = DownloadFileName.Clean(fileName);
        try
        {
            starter.Start(new Uri(saved.Address, FileRequestRules.PathAndQueryForServer(link)), name);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return NotStarted("The download could not be started.");
        }

        return new DownloadOutcome(DownloadResult.Started, name, null);
    }

    private static DownloadOutcome NotStarted(string message) => new(DownloadResult.NotStarted, null, message);
}
