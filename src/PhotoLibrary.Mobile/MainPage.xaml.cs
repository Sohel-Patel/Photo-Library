using PhotoLibrary.Mobile.Connect;

namespace PhotoLibrary.Mobile;

public partial class MainPage : ContentPage
{
    public MainPage(AppFileRequests files)
    {
        InitializeComponent();

        // The page's photos and videos come through the app (see AppFileRequests): they are asked from https://0.0.0.1/api/v1/files/...
        // and fetched from the chosen server. The page never loads anything from a plain-http address.
        blazorWebView.WebResourceRequested += files.OnWebResourceRequested;
    }
}
