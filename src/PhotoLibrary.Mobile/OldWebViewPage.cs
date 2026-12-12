using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

/// <summary>
/// The page the app shows INSTEAD of its web pages when Android System WebView is too old to run them (task 3.8d, owner decision of
/// 2026-12-11): a title, one plain message and a button that opens the Play Store. It is native on purpose: the web page cannot start here.
/// </summary>
public sealed class OldWebViewPage : ContentPage
{
    private readonly Label _problem;

    public OldWebViewPage()
    {
        BackgroundColor = Color.FromArgb(ScreenEdges.PageColor);
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);

        var title = new Label { Text = WebViewRules.Title, FontSize = 24, FontAttributes = FontAttributes.Bold, TextColor = Colors.Black, AutomationId = "old-webview-title" };
        var message = new Label { Text = WebViewRules.Message, FontSize = 16, TextColor = Colors.Black, AutomationId = "old-webview-message" };
        var button = new Button { Text = WebViewRules.UpdateButton, MinimumHeightRequest = 48, AutomationId = "old-webview-button" };
        _problem = new Label { FontSize = 14, TextColor = Color.FromArgb("#5b6575"), IsVisible = false, AutomationId = "old-webview-problem" };
        button.Clicked += async (_, _) => await OpenPlayStoreAsync();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = new Thickness(20), Spacing = 16, Children = { title, message, button, _problem } },
        };
    }

    // The Play Store app first (market://), then its web page; a phone with neither says so in words.
    private async Task OpenPlayStoreAsync()
    {
        foreach (var address in new[] { WebViewRules.PlayStoreAddress, WebViewRules.WebAddress })
        {
            try
            {
                if (await Launcher.Default.OpenAsync(new Uri(address)))
                {
                    _problem.IsVisible = false;
                    return;
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Try the next address.
            }
        }

        _problem.Text = WebViewRules.CouldNotOpen;
        _problem.IsVisible = true;
    }
}
