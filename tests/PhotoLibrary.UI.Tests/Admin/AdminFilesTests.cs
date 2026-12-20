using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>The admin's pages, the top bar and the route rules, read as plain text (a browser is used by check 4.6).</summary>
public sealed class AdminFilesTests
{
    private static string Web(params string[] path) => RepoFiles.Read(["src", "PhotoLibrary.Web", .. path]);

    private static string TopBar() => RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "TopBar.razor");

    [Theory]
    [InlineData("Admin/UsersPage.razor", "@page \"/admin/users\"")]
    [InlineData("Admin/ReportPage.razor", "@page \"/admin/report\"")]
    public void AdminPages_NeedTheAdminRole(string file, string route)
    {
        var page = Web("Pages", file);

        Assert.Contains(route, page, StringComparison.Ordinal);
        Assert.Contains("@attribute [Authorize(Roles = Roles.Admin)]", page, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordPage_IsForEveryAccount()
    {
        var page = Web("Pages", "Account", "PasswordPage.razor");

        Assert.Contains("@page \"/account/password\"", page, StringComparison.Ordinal);
        Assert.Contains("@attribute [Authorize]", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Roles.Admin", page, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"current-password\"", page, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"new-password\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Home.razor")]
    [InlineData("TrashPage.razor")]
    [InlineData("ConnectPhonePage.razor")]
    public void MemberPages_SendTheAdminToTheUsersPage(string file)
    {
        Assert.Contains("<MemberArea>", Web("Pages", file), StringComparison.Ordinal);
        Assert.Contains("admin/users", Web("MemberArea.razor"), StringComparison.Ordinal);
        Assert.Contains("Roles.Admin", Web("MemberArea.razor"), StringComparison.Ordinal);
    }

    [Fact]
    public void ALoggedInPersonWhoIsNotAllowed_SeesNotFound_NotTheLoginPage()
    {
        var app = Web("App.razor");

        Assert.Contains("IsAuthenticated == true", app, StringComparison.Ordinal);
        Assert.Contains("<PhotoLibrary.Web.Pages.NotFound />", app, StringComparison.Ordinal);
        Assert.Contains("<RedirectToLogin />", app, StringComparison.Ordinal);
    }

    [Fact]
    public void TopBar_AdminSeesServerPages_MemberSeesPhotoPages()
    {
        var bar = TopBar();
        var admin = bar[..bar.IndexOf("else", StringComparison.Ordinal)];
        var member = bar[bar.IndexOf("else", StringComparison.Ordinal)..];

        Assert.Contains("href=\"admin/users\"", admin, StringComparison.Ordinal);
        Assert.Contains("href=\"admin/report\"", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"trash\"", admin, StringComparison.Ordinal);
        Assert.DoesNotContain("connect-phone", admin, StringComparison.Ordinal);
        Assert.Contains("href=\"trash\"", member, StringComparison.Ordinal);
        Assert.Contains("href=\"connect-phone\"", member, StringComparison.Ordinal);
        Assert.DoesNotContain("admin/", member[..member.IndexOf("account/password", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void TopBar_BothKindsOfAccountHaveAPasswordLink()
    {
        var bar = TopBar();

        Assert.Contains("href=\"account/password\"", bar, StringComparison.Ordinal);
        Assert.Equal(1, bar.Split("account/password", StringSplitOptions.None).Length - 1); // one link, outside both branches
    }

    [Fact]
    public void EveryAdminAction_AsksFirst_WithAQuestionDialog()
    {
        var page = Web("Pages", "Admin", "UsersPage.razor");

        foreach (var action in new[] { "TurnOff", "TurnOn", "SignOut", "Delete", "Quota", "Password" })
        {
            Assert.Contains($"case UserAction.{action}:", page, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("@onclick=\"() => Client.", page, StringComparison.Ordinal); // a button never calls the server by itself
        Assert.Contains("disabled=\"@(!user.CanDelete)\"", page, StringComparison.Ordinal); // delete is off while the account has photos
    }

    [Fact]
    public void ReportPage_ShowsOnlyNumbers()
    {
        var page = Web("Pages", "Admin", "ReportPage.razor");

        Assert.DoesNotContain("FileName", page, StringComparison.Ordinal);
        Assert.DoesNotContain("RelativePath", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Failed.", page, StringComparison.Ordinal);
    }

    [Fact]
    public void LoginPage_ShowsTheTurnedOffNotice()
    {
        var page = Web("Pages", "Login.razor");

        Assert.Contains("Session.LoggedOutNotice", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"login-notice\"", page, StringComparison.Ordinal);
    }
}
