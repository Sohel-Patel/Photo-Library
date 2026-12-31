using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>The phone's screens of family accounts (task 4.6g), read as text: no phone, no MAUI.</summary>
public sealed class FamilyScreensTests
{
    [Fact]
    public void TheVersionCode_IsEleven_AndTheShownVersionIsZeroPointSix()
    {
        // 4 was 0.2.0; 5 was 0.2.1; 6 is 0.2.2 (the installer brings FFmpeg; the phone app is unchanged, but every release raises the code); 7 is 0.3.0; 8 is 0.4.0 (select many photos); 9 is 0.4.1 ("Forgot password?", task 4.10); 10 is 0.5.0 ("What to back up", task 5.2); 11 is 0.6.0 (HTTPS and automatic backup, tasks 5.4 and 5.3).
        Assert.Equal("11", MobileProjectFiles.Setting("ApplicationVersion"));
        Assert.Equal("0.6", MobileProjectFiles.Setting("ApplicationDisplayVersion"));
    }

    [Fact]
    public void TheConnectScreen_SendsAnInviteToCreateAccount_AndAPairingCodeToPairing()
    {
        var connect = MobileProjectFiles.Read("Components", "Pages", "Connect.razor");

        Assert.Contains("InviteLink.Parse(scan.Text).IsValid", connect);
        Assert.Contains("OpenInviteAsync", connect);
        Assert.Contains("PairAsync(confirmed: false)", connect);
        Assert.Contains("\"create-account\"", connect);
        Assert.Contains("Make a new account on this phone?", connect);
    }

    [Fact]
    public void ScanFile_TakesAnInvite_DebugOnly()
    {
        // The scan file replaces the camera and hands over ANY text, so an invite link goes through the same path as a real scan.
        var file = MobileProjectFiles.Read("Connect", "DebugScanFile.cs");
        Assert.StartsWith("#if DEBUG", file.TrimStart('﻿', ' ', '\r', '\n'));
        Assert.Contains("ScanResult.Scanned(text)", file);
        Assert.DoesNotContain("/pair", file);

        var program = MobileProjectFiles.Read("MauiProgram.cs");
        var inDebug = Regex.Matches(program, @"#if DEBUG(.*?)(#else|#endif)", RegexOptions.Singleline).Sum(m => Regex.Matches(m.Groups[1].Value, "DebugScanFile").Count);
        Assert.Equal(Regex.Matches(program, "DebugScanFile").Count, inDebug);
    }

    [Fact]
    public void TheCreateAccountScreen_HasTheFieldsAndTheWords()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "CreateAccount.razor");

        Assert.Contains("@page \"/create-account\"", page);
        Assert.Contains("Create your account", page);
        Assert.Contains("Your name", page);
        Assert.Contains("Password again", page);
        Assert.Contains("Create account", page);
        Assert.Contains("Ask for a new invite", page);
        Assert.Contains("type=\"password\"", page);
        Assert.DoesNotContain("@code\n    private string _code", page); // the invite code is not on the page: PhoneInvite keeps it
        Assert.DoesNotContain("Console.", page);
    }

    [Fact]
    public void TheChangePasswordScreen_IsInSettings_AndKeepsThePhoneLoggedIn()
    {
        var settings = MobileProjectFiles.Read("Components", "Pages", "Settings.razor");
        var page = MobileProjectFiles.Read("Components", "Pages", "ChangePassword.razor");

        Assert.Contains("data-testid=\"change-password\"", settings);
        Assert.Contains("\"change-password\"", settings);
        Assert.Contains("@page \"/change-password\"", page);
        Assert.Contains("ChangePasswordState", page);
        Assert.DoesNotContain("LogoutAsync", page); // the phone stays logged in
    }

    [Fact]
    public void ThePhoneSession_SaysItIsAPhone_AndTheLoginPageShowsTheTurnedOffWords()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");
        var login = MobileProjectFiles.Read("Components", "Pages", "Login.razor");

        Assert.Contains("client: LoginClients.Phone", program);
        Assert.Contains("Session.LoggedOutNotice", login);
        Assert.Contains("PhoneInvite", program);
    }
}
