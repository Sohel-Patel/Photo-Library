using Android.Gms.Common;
using Android.Gms.Common.ModuleInstall;
using CancellationToken = System.Threading.CancellationToken;
using Android.Gms.Tasks;
using PhotoLibrary.UI.Connect;
using Xamarin.Google.MLKit.Vision.CodeScanner;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Asks Google Play services whether the scanner module is installed, and installs it when it is not (task 3.8e). Found on the Oppo
/// after Play services updated: the module was gone, and the scanner failed when it was started. Now the app checks first
/// (<c>ModuleInstallClient.AreModulesAvailable</c>) and, if needed, asks for the install (<c>InstallModules</c>) and follows its progress.
/// </summary>
public sealed class GoogleScannerModule(Android.Content.Context context, IGmsBarcodeScanner scanner) : IScannerModule
{
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        var client = ModuleInstall.GetClient(context);
        var answer = await Await(client.AreModulesAvailable(scanner), cancellationToken);
        return answer is ModuleAvailabilityResponse response && response.AreModulesAvailable();
    }

    public async Task<bool> InstallAsync(IProgress<int?> percent, CancellationToken cancellationToken)
    {
        var client = ModuleInstall.GetClient(context);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = new InstallListener(percent, done);
        var request = ModuleInstallRequest.NewBuilder()!
            .AddApi(scanner)!
            .SetListener(listener)!
            .Build()!;

        var answer = await Await(client.InstallModules(request), cancellationToken);
        if (answer is ModuleInstallResponse response && response.AreModulesAlreadyInstalled())
        {
            return true;
        }

        using var stop = cancellationToken.Register(() => done.TrySetCanceled(cancellationToken));
        return await done.Task;
    }

    // Our own listener (not the AsAsync helper): a cancel must never throw inside Android's callback (see GoogleQrScanner).
    private static async Task<Java.Lang.Object?> Await(Android.Gms.Tasks.Task task, CancellationToken cancellationToken)
    {
        var listener = new JavaTaskListener();
        _ = task.AddOnSuccessListener(listener)!.AddOnFailureListener(listener)!.AddOnCanceledListener(listener);
        using var stop = cancellationToken.Register(() => listener.Result.TrySetCanceled(cancellationToken));
        return await listener.Result.Task;
    }
}

internal sealed class JavaTaskListener : Java.Lang.Object, IOnSuccessListener, IOnFailureListener, IOnCanceledListener
{
    public TaskCompletionSource<Java.Lang.Object?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void OnSuccess(Java.Lang.Object? result) => Result.TrySetResult(result);

    public void OnFailure(Java.Lang.Exception e) => Result.TrySetException(new InvalidOperationException(e.Message ?? "The task failed."));

    public void OnCanceled() => Result.TrySetCanceled();
}

/// <summary>Follows the install: percent while it downloads, then done (true) or failed / cancelled (false).</summary>
internal sealed class InstallListener(IProgress<int?> percent, TaskCompletionSource<bool> done) : Java.Lang.Object, IInstallStatusListener
{
    public void OnInstallStatusUpdated(ModuleInstallStatusUpdate update)
    {
        var state = update.InstallStateCode();
        if (state == ModuleInstallStatusUpdate.InstallState.StateCompleted)
        {
            done.TrySetResult(true);
        }
        else if (state == ModuleInstallStatusUpdate.InstallState.StateFailed
                 || state == ModuleInstallStatusUpdate.InstallState.StateCanceled)
        {
            done.TrySetResult(false);
        }
        else
        {
            var info = update.GetProgressInfo();
            percent.Report(info is { TotalBytesToDownload: > 0 } ? (int)(info.BytesDownloaded * 100 / info.TotalBytesToDownload) : null);
        }
    }
}
