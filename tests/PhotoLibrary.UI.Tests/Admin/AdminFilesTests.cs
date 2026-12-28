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
    [InlineData("Admin/InvitesPage.razor", "@page \"/admin/invites\"")]
    public void AdminPages_NeedTheAdminRole(string file, string route)
    {
        var page = Web("Pages", file);

        Assert.Contains(route, page, StringComparison.Ordinal);
        Assert.Contains("@attribute [Authorize(Roles = Roles.Admin)]", page, StringComparison.Ordinal);
    }

    [Fact]
    public void ForgotPasswordPage_NeedsNoLogin_AndHasNoInlineScript()
    {
        // Task 4.10. The Content-Security-Policy blocks inline scripts anyway; this keeps the page from relying on one.
        var page = Web("Pages", "ForgotPasswordPage.razor");

        Assert.Contains("@page \"/forgot-password\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("[Authorize", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" onclick=\"", page, StringComparison.Ordinal);
        Assert.Contains("Reset the admin password", page, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"new-password\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void ForgotPasswordPage_StartMenuNames_AreOneBoxEach()
    {
        // Gate 4.10f, check 3.R-web at 360 px: a bold name that wrapped lay over the name before it (rule R3). An inline-block is one box.
        var page = Web("Pages", "ForgotPasswordPage.razor");

        Assert.Contains("<strong class=\"ui-name\">PhotoLibrary</strong>", page, StringComparison.Ordinal);
        Assert.Contains("<strong class=\"ui-name\">Reset the admin password</strong>", page, StringComparison.Ordinal);
        Assert.Matches(@"\.forgot-page \.ui-name \{\s*display: inline-block;", Web("wwwroot", "css", "app.css"));
    }

    [Fact]
    public void LoginPage_HasTheForgotPasswordLink()
    {
        Assert.Contains("ForgotPasswordHref=\"forgot-password\"", Web("Pages", "Login.razor"), StringComparison.Ordinal);
        Assert.Contains("Forgot password?", RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "LoginForm.razor"), StringComparison.Ordinal);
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
        Assert.Contains("href=\"admin/invites\"", admin, StringComparison.Ordinal);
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

/// <summary>The invites page, the /invite page and the setup wizard's words, read as plain text (a browser is used by checks 4.6 and 2.3).</summary>
public sealed class InviteFilesTests
{
    private static string Web(params string[] path) => RepoFiles.Read(["src", "PhotoLibrary.Web", .. path]);

    [Fact]
    public void InvitesPage_HasNoCodeAndMakesNoInviteWhenItOpens()
    {
        var page = Web("Pages", "Admin", "InvitesPage.razor");
        var opening = page[page.IndexOf("OnInitializedAsync", StringComparison.Ordinal)..page.IndexOf("private void OnChanged", StringComparison.Ordinal)];

        Assert.DoesNotContain("MakeAsync", opening, StringComparison.Ordinal); // only the list is read when the page opens
        Assert.Contains("@onsubmit=\"MakeAsync\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("@_state.Link", page, StringComparison.Ordinal); // the secret is drawn as a picture only
        Assert.Contains("QrImage.ToDataUri(link)", page, StringComparison.Ordinal);
    }

    [Fact]
    public void InvitesPage_LeavingItCancelsNothing()
    {
        var page = Web("Pages", "Admin", "InvitesPage.razor");
        var dispose = page[page.IndexOf("public void Dispose", StringComparison.Ordinal)..];

        Assert.DoesNotContain("CancelAsync", dispose, StringComparison.Ordinal);
        Assert.DoesNotContain("CancelInvite", dispose, StringComparison.Ordinal);
    }

    [Fact]
    public void InvitesPage_ListShowsLabelAndStatus_AndCancelButtonsAreTestable()
    {
        var page = Web("Pages", "Admin", "InvitesPage.razor");

        Assert.Contains("data-testid=\"invite-item-name\"", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"invite-item-status\"", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"invite-cancel\"", page, StringComparison.Ordinal);
        Assert.Contains("AdminTexts.CanCancelInvite", page, StringComparison.Ordinal);
    }

    [Fact]
    public void InvitePage_NeedsNoLogin_AndNeverReadsTheAddressFragment()
    {
        var page = Web("Pages", "InvitePage.razor");

        Assert.Contains("@page \"/invite\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("[Authorize]", page, StringComparison.Ordinal);
        Assert.DoesNotContain("@code", page, StringComparison.Ordinal); // no code at all: nothing can read or send the secret
        Assert.DoesNotContain("@inject", page, StringComparison.Ordinal);
        Assert.Contains("Scan QR code", page, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupWizard_AdminStepSaysTheAdminIsOnlyForTheServer()
    {
        var step = Web("Pages", "Setup", "AdminStep.razor");

        Assert.Contains("only for running the server", step, StringComparison.Ordinal);
        Assert.Contains("no photos", step, StringComparison.Ordinal);
        Assert.Contains("invite your family", step, StringComparison.Ordinal);
        Assert.DoesNotContain("You can add accounts for your family later", step, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupWizard_LastPageLinksToTheInvitesPage_NotToConnectAPhone()
    {
        var done = Web("Pages", "Setup", "DoneStep.razor");

        Assert.Contains("href=\"admin/invites\"", done, StringComparison.Ordinal);
        Assert.Contains("Invite a family member", done, StringComparison.Ordinal);
        Assert.DoesNotContain("connect-phone", done, StringComparison.Ordinal);
        Assert.DoesNotContain("Open my photos", done, StringComparison.Ordinal);
        Assert.Contains("class=\"tap-link\"", done, StringComparison.Ordinal); // a phone-sized tap target
        Assert.DoesNotContain("QrImage", done, StringComparison.Ordinal);
    }

    [Fact]
    public void TopBar_LinksWrapInsteadOfSpillingSideways()
    {
        // Gate 4.6j (check 3.R-web): with the "Password" link the bar was too wide at browser zoom 200 % and at 32 px text on a phone.
        var css = Web("wwwroot", "css", "app.css");
        var nav = css[css.IndexOf(".top-nav {", StringComparison.Ordinal)..];
        nav = nav[..nav.IndexOf('}', StringComparison.Ordinal)];

        Assert.Contains("flex-wrap: wrap", nav, StringComparison.Ordinal);
        Assert.Contains("@media (max-width: 720px)", css, StringComparison.Ordinal);
    }

    [Fact]
    public void TopBar_UserNameIsNeverCutWithDots()
    {
        var css = Web("wwwroot", "css", "app.css");
        var name = css[css.IndexOf(".user-name {", StringComparison.Ordinal)..];
        name = name[..name.IndexOf('}', StringComparison.Ordinal)];

        Assert.DoesNotContain("text-overflow", name, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere", name, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportFacts_AreOneColumnOnAPhone()
    {
        // Gate 4.6j (check 3.R-web): at 32 px text the two-column list of the report pushed the page sideways.
        var css = Web("wwwroot", "css", "app.css");
        var from = css.IndexOf("A phone or big text: the name over its number", StringComparison.Ordinal);

        Assert.True(from > 0, "the phone rule of .report-facts is missing");
        Assert.Contains("grid-template-columns: minmax(0, 1fr)", css[from..], StringComparison.Ordinal);
    }
}