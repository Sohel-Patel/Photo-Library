namespace PhotoLibrary.UI.Connect;

/// <summary>
/// The part of the phone that holds the scanner's module. Google's code scanner lives in a small module inside Google Play services;
/// it is not always there (a new phone, an update of Play services, a cleaned cache). The Android code answers these two questions.
/// </summary>
public interface IScannerModule
{
    /// <summary>Is the module installed and ready right now?</summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Asks Google Play services to install the module and waits until it is ready. <paramref name="percent"/> gets 0 to 100 while it
    /// downloads (or null while the size is not known). Returns false when it could not be installed (no internet, no space, refused).
    /// </summary>
    Task<bool> InstallAsync(IProgress<int?> percent, CancellationToken cancellationToken);
}

/// <summary>
/// Makes sure the scanner module is there BEFORE the scanner opens (task 3.8e): check, then install with a progress text, then scan.
/// When it still cannot start, the person gets a calm message and the "type the address" way stays open.
/// </summary>
public sealed class ScannerPreparation(IScannerModule module)
{
    public const string Downloading = "Downloading the scanner…";

    public const string NotReady =
        "The scanner could not be made ready on this phone right now. Check your internet connection and try again, or type the address instead.";

    /// <summary>The words shown while the module downloads, with the percent when it is known.</summary>
    public static string DownloadingText(int? percent) => percent is >= 0 and <= 100 ? $"{Downloading} {percent}%" : Downloading;

    /// <summary>Null when the scanner can start. Otherwise the calm answer to give the person.</summary>
    public async Task<ScanResult?> PrepareAsync(IProgress<string>? status, CancellationToken cancellationToken)
    {
        bool available;
        try
        {
            available = await module.IsAvailableAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            available = false; // the question itself failed: try the install, it gives the real answer
        }

        if (available)
        {
            return null;
        }

        status?.Report(Downloading);
        try
        {
            if (await module.InstallAsync(new DirectProgress(status), cancellationToken))
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // falls through to the calm message
        }

        return ScanResult.NotAvailable(NotReady);
    }

    // Progress<T> posts to another thread; the Connect screen needs the order of the messages kept, so this one calls straight away.
    private sealed class DirectProgress(IProgress<string>? status) : IProgress<int?>
    {
        public void Report(int? value) => status?.Report(DownloadingText(value));
    }
}

/// <summary>An <see cref="IProgress{T}"/> that calls its action straight away (the built-in <c>Progress&lt;T&gt;</c> posts later and can reorder texts).</summary>
public sealed class ScanStatusReporter(Action<string> report) : IProgress<string>
{
    public void Report(string value) => report(value);
}
