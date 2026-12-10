using Android.Gms.Extensions;
using Xamarin.Google.MLKit.Vision.Barcode.Common;
using Xamarin.Google.MLKit.Vision.CodeScanner;
using PhotoLibrary.UI.Connect;

// Asks Google Play services to download the scanner module when the app is installed, so the first scan does not have to wait for it.
[assembly: Android.App.MetaData("com.google.mlkit.vision.DEPENDENCIES", Value = "barcode_ui")]

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Google's code scanner (Google Play services). Its own screen opens over the app and reads the QR code; the app gets only the text.
/// No camera permission for our app. On a phone without Google Play services (or with no internet for the first download of the
/// module) it answers <see cref="ScanOutcome.NotAvailable"/> with a plain reason.
/// </summary>
public sealed class GoogleQrScanner : IQrScanner
{
    public async Task<ScanResult> ScanAsync(CancellationToken cancellationToken)
    {
        var context = Platform.CurrentActivity ?? (Android.Content.Context?)Android.App.Application.Context;
        if (context is null)
        {
            return ScanResult.NotAvailable("The scanner could not start. Try again.");
        }

        try
        {
            var options = new GmsBarcodeScannerOptions.Builder()
                .SetBarcodeFormats(Barcode.FormatQrCode)!
                .Build()!;
            var scanner = GmsBarcodeScanning.GetClient(context, options);
            var barcode = (Barcode?)await scanner.StartScan().AsAsync<Barcode>();
            var text = barcode?.RawValue;
            return string.IsNullOrEmpty(text) ? ScanResult.Cancelled() : ScanResult.Scanned(text);
        }
        catch (OperationCanceledException)
        {
            return ScanResult.Cancelled(); // Back, or the close button of Google's scanner
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ScanResult.NotAvailable(ReasonFor(ex));
        }
    }

    // Never put the scanner's own text into the answer without a look: it can be long and technical. The kinds that matter get plain words.
    private static string ReasonFor(Exception ex)
    {
        var text = ex.Message ?? "";
        if (text.Contains("Google Play", StringComparison.OrdinalIgnoreCase) || text.Contains("API: ", StringComparison.OrdinalIgnoreCase))
        {
            return "The scanner needs Google Play services, and it is not available on this phone. Type the address instead.";
        }

        if (text.Contains("network", StringComparison.OrdinalIgnoreCase) || text.Contains("download", StringComparison.OrdinalIgnoreCase))
        {
            return "The scanner has to download a small module once. Connect to the internet and try again, or type the address instead.";
        }

        return "The scanner could not start. Try again, or type the address instead.";
    }
}
