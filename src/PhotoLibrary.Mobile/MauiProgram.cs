using Microsoft.Extensions.Logging;

namespace PhotoLibrary.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();

#if DEBUG
        // Lets Chrome (chrome://inspect) and the phone check look into the app's page. Debug builds only:
        // a Release build cannot be inspected.
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
