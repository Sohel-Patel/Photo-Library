#if DEBUG
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

// DEBUG BUILDS ONLY. This whole file sits inside one #if DEBUG, and the only place that uses it (MauiProgram) does too, so a Release
// app has no class, no file name and no code path for it (a test and check 3.5 prove it).
//
// Why it exists: no tool can show a picture to a real phone's camera. The phone check writes the QR text into the file
// "pairing-scan.txt" in the app's private folder (adb run-as works on a Debug app only) and taps "Scan QR code": the app then goes
// through the very same code as after a real scan.

/// <summary>Takes the place of the scanner while the file <c>pairing-scan.txt</c> exists in the app's private folder.</summary>
public sealed class DebugScanFile(IQrScanner realScanner, string folder) : IQrScanner
{
    public const string FileName = "pairing-scan.txt";

    public async Task<ScanResult> ScanAsync(CancellationToken cancellationToken, IProgress<string>? status = null)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
        {
            return await realScanner.ScanAsync(cancellationToken, status);
        }

        var text = (await File.ReadAllTextAsync(path, cancellationToken)).Trim();
        File.Delete(path); // once
        return ScanResult.Scanned(text);
    }
}
#endif
