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
    public async Task<ScanResult> ScanAsync(CancellationToken cancellationToken, IProgress<string>? status = null)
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
            var scanner = GmsBarcodeScanning.GetClient(context, options)!;
            // Task 3.8e: the scanner lives in a module of Google Play services that can be missing (found on the Oppo after a Play update).
            // Check first, install with a progress text if needed, and only then open the scanner.
            var notReady = await new ScannerPreparation(new GoogleScannerModule(context, scanner)).PrepareAsync(status, cancellationToken);
            if (notReady is not null)
            {
                return notReady;
            }

            // Not AsAsync: when the person presses Back, that helper calls SetException(null), which throws inside Android's callback and closes the app.
            var listener = new ScanListener();
            _ = scanner.StartScan()!.AddOnSuccessListener(listener)!.AddOnFailureListener(listener)!.AddOnCanceledListener(listener);
            var barcode = await listener.Result.Task;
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

/// <summary>
/// Hears how Google's scanner ended: a code (success), Back or the close button (cancelled), or a problem (failure). Each way ends the
/// task in a normal way, so a cancel can never throw inside Android's own callback.
/// </summary>
internal sealed class ScanListener : Java.Lang.Object,
    Android.Gms.Tasks.IOnSuccessListener, Android.Gms.Tasks.IOnFailureListener, Android.Gms.Tasks.IOnCanceledListener
{
    public TaskCompletionSource<Barcode?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void OnSuccess(Java.Lang.Object? result) => Result.TrySetResult(result as Barcode);

    public void OnFailure(Java.Lang.Exception e) => Result.TrySetException(new InvalidOperationException(e.Message ?? "The scanner failed."));

    public void OnCanceled() => Result.TrySetCanceled();
}
