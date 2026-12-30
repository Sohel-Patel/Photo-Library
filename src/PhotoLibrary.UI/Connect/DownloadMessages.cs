namespace PhotoLibrary.UI.Connect;

/// <summary>What one message says about its download.</summary>
public enum DownloadMessageKind
{
    /// <summary>The file is still coming: the message stays, whatever page is open.</summary>
    Saving,
    Saved,
    Failed,
}

/// <summary>One message on the screen. The same object from the tap on Download to its end.</summary>
public sealed class DownloadMessage(string link, string text)
{
    internal string Link { get; } = link;

    public string Text { get; internal set; } = text;

    public DownloadMessageKind Kind { get; internal set; } = DownloadMessageKind.Saving;
}

/// <summary>
/// The messages about downloads in the phone app. They belong to the app and not to the open photo: "Saving ... Keep the app open." must stay in
/// sight on every page until the file is saved or the download failed, else nobody knows when the app may be closed. One for the whole app;
/// the component <c>DownloadMessageList</c> shows them above every page.
/// </summary>
/// <param name="download">Loads and saves one file (<see cref="FileDownloader.DownloadAsync"/>).</param>
public sealed class DownloadMessages(Func<string, string?, CancellationToken, Task<DownloadOutcome>> download, TimeProvider time)
{
    /// <summary>So long "Saved" stays. A failure stays until the person closes it.</summary>
    public static readonly TimeSpan SavedStays = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly List<DownloadMessage> _all = [];

    /// <summary>Something changed. It can come from any thread.</summary>
    public event Action? Changed;

    /// <summary>The newest first.</summary>
    public IReadOnlyList<DownloadMessage> All
    {
        get
        {
            lock (_lock)
            {
                return [.. _all];
            }
        }
    }

    /// <summary>
    /// The Download button. Closing the photo does not stop it. A second tap for a file that is still coming does nothing.
    /// </summary>
    public async Task DownloadAsync(string appLink, string? fileName)
    {
        var message = new DownloadMessage(appLink, DownloadTexts.Saving(DownloadFileName.Clean(fileName)));
        lock (_lock)
        {
            if (_all.Exists(other => other.Kind == DownloadMessageKind.Saving && other.Link == appLink))
            {
                return;
            }

            _all.RemoveAll(other => other.Kind != DownloadMessageKind.Saving); // old results make room; a running download never does
            _all.Insert(0, message);
        }

        Changed?.Invoke();

        DownloadOutcome outcome;
        try
        {
            outcome = await download(appLink, fileName, CancellationToken.None);
        }
        catch (Exception)
        {
            outcome = new DownloadOutcome(DownloadResult.NotSaved, null, DownloadTexts.CannotSave); // "Saving..." must never stay for ever
        }

        lock (_lock)
        {
            message.Kind = outcome.Saved ? DownloadMessageKind.Saved : DownloadMessageKind.Failed;
            message.Text = outcome.Saved ? DownloadTexts.Saved(outcome.FileName!) : outcome.Message ?? DownloadTexts.CannotSave;
        }

        Changed?.Invoke();
        if (outcome.Saved)
        {
            _ = CloseLaterAsync(message);
        }
    }

    /// <summary>Takes a message away. Not while its file is still coming.</summary>
    public void Close(DownloadMessage message)
    {
        lock (_lock)
        {
            if (message.Kind == DownloadMessageKind.Saving || !_all.Remove(message))
            {
                return;
            }
        }

        Changed?.Invoke();
    }

    private async Task CloseLaterAsync(DownloadMessage message)
    {
        await Task.Delay(SavedStays, time);
        Close(message);
    }
}
