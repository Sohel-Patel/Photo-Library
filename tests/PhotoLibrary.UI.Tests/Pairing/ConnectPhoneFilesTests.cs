using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Pairing;

/// <summary>The pages and links of "Connect a phone", read as plain text (a browser is used by the visual checks).</summary>
public sealed class ConnectPhoneFilesTests
{
    private static string Web(params string[] path) => RepoFiles.Read(["src", "PhotoLibrary.Web", .. path]);

    [Fact]
    public void TopBar_HasAConnectAPhoneLink()
    {
        var topBar = RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "TopBar.razor");

        Assert.Contains("href=\"connect-phone\"", topBar, StringComparison.Ordinal);
        Assert.Contains(">Connect a phone<", topBar, StringComparison.Ordinal);
    }

    [Fact]
    public void ConnectPhonePage_NeedsALogin_AndAsksForTheCodeOnlyAfterAClick()
    {
        var page = Web("Pages", "ConnectPhonePage.razor");

        Assert.Contains("@page \"/connect-phone\"", page, StringComparison.Ordinal);
        Assert.Contains("@attribute [Authorize]", page, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"ShowAsync\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("OnInitializedAsync", page, StringComparison.Ordinal); // no code is made when the page opens
    }

    [Fact]
    public void ConnectPhonePage_NeverPrintsTheLink()
    {
        var page = Web("Pages", "ConnectPhonePage.razor");

        Assert.DoesNotContain("@State.Link", page, StringComparison.Ordinal);
        Assert.Contains("QrImage.ToDataUri(State.Link)", page, StringComparison.Ordinal);
    }

    [Fact]
    public void PairPage_NeedsNoLogin_AndNeverReadsTheAddressFragment()
    {
        var page = Web("Pages", "PairPage.razor");

        Assert.Contains("@page \"/pair\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("[Authorize]", page, StringComparison.Ordinal);
        Assert.DoesNotContain("@code", page, StringComparison.Ordinal); // no code at all: nothing can read or send the secret
        Assert.DoesNotContain("@inject", page, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupWizardsLastPage_HasOnlyAnInviteLink_NoQrCode()
    {
        var done = Web("Pages", "Setup", "DoneStep.razor");

        Assert.Contains("href=\"admin/invites\"", done, StringComparison.Ordinal); // since 4.6f the admin invites people; "Connect a phone" is for members
        Assert.Contains("class=\"tap-link\"", done, StringComparison.Ordinal); // a phone-sized tap target (found by check 3.R-web)
        Assert.Contains(".tap-link", Web("wwwroot", "css", "app.css"), StringComparison.Ordinal);
        Assert.DoesNotContain("QrImage", done, StringComparison.Ordinal);
    }
}
