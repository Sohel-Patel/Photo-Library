namespace PhotoLibrary.Mobile.Tests;

/// <summary>Task 4.10: "Forgot password?" in the phone app, read as text (no phone, no MAUI).</summary>
public sealed class ForgotPasswordScreenTests
{
    [Fact]
    public void PhoneLogin_ForgotPasswordLink_OpensTheAskTheAdminScreen()
    {
        var login = MobileProjectFiles.Read("Components", "Pages", "Login.razor");
        Assert.Contains("ForgotPasswordHref=\"forgot-password\"", login);

        var page = MobileProjectFiles.Read("Components", "Pages", "ForgotPassword.razor");
        Assert.Contains("@page \"/forgot-password\"", page);
        Assert.Contains("Ask the person who runs the server.", page);
        Assert.Contains("use a web browser on the PC", page);
        Assert.DoesNotContain("<input", page); // no form on the phone: the admin never logs in there
    }

    [Fact]
    public void BackToLogin_KeepsTheHistoryOneEntryLong()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "ForgotPassword.razor");

        Assert.Contains("Navigation.NavigateTo(\"login\", replace: true)", page);
    }
}
