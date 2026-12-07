using Android.App;
using Android.Content;
using PhotoLibrary.UI.Connect;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Saves a file with Android's DownloadManager (task 3.3c): the system downloads it by itself, even when the app goes to the
/// background, saves it in the public Downloads folder and shows its own notification with the progress. From Android 10 on,
/// saving into Downloads needs no permission (that is why the lowest Android version of the app is 10).
/// It is only given a link that <see cref="FileDownloader"/> has checked: the signed link of an original, the saved server
/// address, the home-network rule and "is it still my server?" were all checked just before. The signed link carries no token.
/// </summary>
public sealed class AndroidDownloadStarter : IDownloadStarter
{
    public void Start(Uri url, string fileName)
    {
        var manager = (DownloadManager?)Android.App.Application.Context.GetSystemService(Context.DownloadService)
            ?? throw new InvalidOperationException("Android has no download manager.");

        using var request = new DownloadManager.Request(AndroidUri.Parse(url.AbsoluteUri)!);
        request.SetTitle(fileName);
        request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
        request.SetDestinationInExternalPublicDir(Android.OS.Environment.DirectoryDownloads, fileName); // fileName is already cleaned: no folder part
        manager.Enqueue(request);
    }
}
