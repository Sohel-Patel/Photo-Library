namespace PhotoLibrary.UI.Connect;

/// <summary>How a scan ended.</summary>
public enum ScanOutcome
{
    /// <summary>A QR code was read. <see cref="ScanResult.Text"/> holds its text.</summary>
    Scanned,

    /// <summary>The person closed the scanner (Back or its close button). Not a problem.</summary>
    Cancelled,

    /// <summary>There is no scanner on this phone (for example no Google Play services), or it failed. <see cref="ScanResult.Reason"/> says why.</summary>
    NotAvailable,
}

/// <summary>The answer of <see cref="IQrScanner.ScanAsync"/>. The text is the pairing code's link: never log it.</summary>
public sealed record ScanResult(ScanOutcome Outcome, string? Text = null, string? Reason = null)
{
    public static ScanResult Cancelled() => new(ScanOutcome.Cancelled);

    public static ScanResult Scanned(string text) => new(ScanOutcome.Scanned, Text: text);

    public static ScanResult NotAvailable(string reason) => new(ScanOutcome.NotAvailable, Reason: reason);

    public override string ToString() => $"ScanResult({Outcome}, text hidden)";
}

/// <summary>
/// Reads one QR code. The phone app uses Google's code scanner (its own screen opens over the app; our app never sees the
/// camera picture and needs no camera permission). The screen only talks to this interface, so the rules stay testable.
/// </summary>
public interface IQrScanner
{
    /// <summary>
    /// <paramref name="status"/> (optional) gets short texts while the scanner is made ready, for example "Downloading the scanner… 40%".
    /// </summary>
    Task<ScanResult> ScanAsync(CancellationToken cancellationToken, IProgress<string>? status = null);
}
