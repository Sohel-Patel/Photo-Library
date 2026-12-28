using System.Text.Json;
using System.Text.RegularExpressions;
using PhotoLibrary.Core.Accounts;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>
/// The README for the people who install PhotoLibrary (task 4.4a), read as text. Its numbers, file names and paths must be
/// the real ones: when the code changes and the README does not, one of these tests fails.
/// </summary>
public sealed class ReadmeTests
{
    private static string Readme() => RepoFiles.Read("README.md");

    private static JsonElement AppSettings() =>
        JsonDocument.Parse(RepoFiles.Read("src", "PhotoLibrary.Server", "appsettings.json")).RootElement;

    [Fact]
    public void Readme_NamesTheInstallerFile_LikeTheInstallerScriptMakesIt()
    {
        // The installer script names its file "PhotoLibrary-Setup-{#AppVersion}.exe".
        Assert.Contains("OutputBaseFilename=PhotoLibrary-Setup-{#AppVersion}", RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss"));
        Assert.Contains("PhotoLibrary-Setup-<version>.exe", Readme());
    }

    [Fact]
    public void Readme_UsesThePortFromTheServerSettings()
    {
        var port = AppSettings().GetProperty("Port").GetInt32();

        Assert.Equal(5080, port);
        Assert.Contains($"http://localhost:{port}", Readme());
        Assert.Contains($"\"Port\"", Readme());
    }

    [Fact]
    public void Readme_UsesTheConfigFilePathTheCodeReallyUses()
    {
        var path = ConfigFileLocator.GetPath(isWindows: true, @"C:\ProgramData", overridePath: null);

        Assert.Equal(@"C:\ProgramData\PhotoLibrary\config.json", path);
        Assert.Contains(path, Readme());
    }

    [Fact]
    public void Readme_UsesTheStartupLogFolderTheCodeReallyUses()
    {
        var folder = ConfigFileLocator.GetStartupLogFolder(isWindows: true, @"C:\ProgramData");

        Assert.Contains(folder!, Readme());
    }

    [Fact]
    public void Readme_NamesTheServiceAndTheProgramFolder_LikeTheInstaller()
    {
        var iss = RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss");
        var readme = Readme();

        Assert.Contains($"#define ServiceName \"{WindowsServiceSetup.ServiceName}\"", iss);
        Assert.Contains($"**{WindowsServiceSetup.ServiceName}**", readme);
        Assert.Contains("#define AppName \"PhotoLibrary\"", iss);
        Assert.Contains(@"DefaultDirName={autopf}\{#AppName}", iss);
        Assert.Contains(@"C:\Program Files\PhotoLibrary", readme);
        Assert.Contains("UninstallDisplayName={#AppName} server", iss);
        Assert.Contains("**PhotoLibrary server**", readme);
    }

    [Fact]
    public void Readme_UploadLimitAndTrashDays_AreTheRealSettings()
    {
        var settings = AppSettings();
        var readme = Readme();

        Assert.Equal(4096, settings.GetProperty("MaxUploadSizeMb").GetInt32());
        Assert.Contains("4 GB", readme);
        Assert.Contains("4,096 MB", readme);
        Assert.Equal(30, settings.GetProperty("TrashDays").GetInt32());
        Assert.Contains("30 days", readme);
        Assert.Equal(30, settings.GetProperty("LibraryRecheckSeconds").GetInt32());
        Assert.Contains("every 30 seconds", readme);
        Assert.Equal(8, settings.GetProperty("Auth").GetProperty("MinPasswordLength").GetInt32());
        Assert.Contains("at least 8 characters", readme);
    }

    [Fact]
    public void Readme_LibraryNotFoundHeading_IsTheOneTheServerShows()
    {
        var folder = new LibraryFolderFacts(Exists: false, IsEmpty: true, HasDatabase: false, MarkerReadResult.Missing);
        var decision = LibraryIdentityRules.Decide(@"D:\PhotoLibrary", folder, "00000000000000000000000000000001");
        var text = LibraryProblemTexts.Describe(decision, folder, @"D:\PhotoLibrary", 30);

        Assert.Contains($"**{text.Headline}**", Readme());
        Assert.Contains(StorageLayout.MarkerFileName, Readme());
    }

    [Fact]
    public void Readme_NamesFfmpeg_ItsLicence_AndTheVersionThatIsBuilt()
    {
        var version = JsonDocument.Parse(RepoFiles.Read("deploy", "ffmpeg", "ffmpeg.json")).RootElement.GetProperty("version").GetString();
        var readme = Readme();

        Assert.Contains($"FFmpeg {version}.", readme);
        Assert.Contains("GNU LGPL, version 2.1 or later", readme);
        Assert.Contains(@"C:\Program Files\PhotoLibrary\ffmpeg", readme);
    }

    [Fact]
    public void Readme_NeedsNoDeveloperTool_AndLinksTheDeveloperGuide()
    {
        var readme = Readme();

        Assert.DoesNotMatch(new Regex(@"\bdotnet\b|\bgit\b|\bnpm\b|ExecutionPolicy|\bsc (stop|start)\b|\bwinget\b"), readme);
        Assert.Contains("(docs/developer-guide.md)", readme);
        Assert.True(File.Exists(Path.Combine(RepoFiles.Root(), "docs", "developer-guide.md")));
    }

    // ---- family accounts (task 4.6h) ----

    [Fact]
    public void Readme_HasTheFamilySections()
    {
        var readme = Readme();

        foreach (var heading in new[]
        {
            "## 4. Add your family (and yourself)",
            "## 5. Install the app on the phone and create your account",
            "## 7. Accounts and passwords",
            "### Updating from 0.1.0 (start fresh)",
        })
        {
            Assert.Contains(heading, readme);
        }

        foreach (var topic in new[]
        {
            "Change your own password",
            "Another phone for the same person",
            "What the admin can do",
            "The admin can never see anybody's photos",
            "This account is turned off.",
            "The admin account does not work in the app",
        })
        {
            Assert.Contains(topic, readme);
        }
    }

    [Fact]
    public void Readme_PartNumbers_PointToTheRightHeadings()
    {
        var readme = Readme();

        // Every "(part N" in the text must name a numbered heading that exists.
        foreach (Match match in Regex.Matches(readme, @"part (\d+)"))
        {
            Assert.Matches(new Regex($@"(?m)^## {match.Groups[1].Value}\. "), readme);
        }

        // Spot checks: the parts that other parts send the reader to.
        Assert.Matches(new Regex(@"(?m)^## 8\. ""Your photo library was not found"""), readme);
        Assert.Matches(new Regex(@"(?m)^## 9\. Moving the library"), readme);
        Assert.Matches(new Regex(@"(?m)^## 12\. Uninstalling"), readme);
    }

    [Fact]
    public void Readme_StartFresh_NamesTheConfigFile()
    {
        var readme = Readme();
        var startFresh = readme[readme.IndexOf("### Updating from 0.1.0 (start fresh)", StringComparison.Ordinal)..];
        var configPath = ConfigFileLocator.GetPath(isWindows: true, @"C:\ProgramData", overridePath: null);

        Assert.Contains("Uninstall", startFresh);
        Assert.Contains("Delete the old library folder", startFresh);
        Assert.Contains($"`{configPath}`", startFresh);
        Assert.Contains("library not found", startFresh);
        Assert.Contains("0.2.0", startFresh);
        Assert.Contains("Scan QR code", startFresh);
    }

    [Fact]
    public void Readme_InviteFacts_AreTheRealSettings()
    {
        var auth = AppSettings().GetProperty("Auth");
        var readme = Readme();

        Assert.Equal(60, auth.GetProperty("InviteMinutes").GetInt32());
        Assert.Contains("**60 minutes**", readme);
        Assert.Contains("**works once**", readme);
        Assert.Equal(8, auth.GetProperty("MinPasswordLength").GetInt32());
        Assert.Contains("(at least 8 characters)", readme);
    }

    [Fact]
    public void Readme_NameRules_AreTheRealRules()
    {
        Assert.Equal(3, MemberNameRules.MinLength);
        Assert.Equal(32, MemberNameRules.MaxLength);
        Assert.Contains("3 to 32 characters: letters, digits, spaces, `.`, `-` and `_`", Readme());

        // The README's example of two names that are too close really is refused.
        Assert.Equal(MemberNameProblem.SameFolder, MemberNameRules.Check("Anna B", "admin", ["admin", "anna_b"]));
    }

    [Fact]
    public void Readme_TurnedOffWords_AreTheOnesTheServerAndTheAppsShow()
    {
        Assert.Contains($"**{AuthSetup.AccountDisabledTitle}**", Readme());
        Assert.Contains(AuthSetup.AccountDisabledTitle, RepoFiles.Read("src", "PhotoLibrary.UI", "Auth", "AuthSession.cs"));
    }

    [Fact]
    public void Readme_ButtonAndLinkNames_ExistInTheScreens()
    {
        var readme = Readme();

        // name in the README -> the file of the screen that really has that text
        var names = new (string Text, string[] File)[]
        {
            ("Users", ["src", "PhotoLibrary.UI", "Components", "TopBar.razor"]),
            ("Invites", ["src", "PhotoLibrary.UI", "Components", "TopBar.razor"]),
            ("Report", ["src", "PhotoLibrary.UI", "Components", "TopBar.razor"]),
            ("Password", ["src", "PhotoLibrary.UI", "Components", "TopBar.razor"]),
            ("Connect a phone", ["src", "PhotoLibrary.UI", "Components", "TopBar.razor"]),
            ("Make an invite", ["src", "PhotoLibrary.Web", "Pages", "Admin", "InvitesPage.razor"]),
            ("Make another invite", ["src", "PhotoLibrary.Web", "Pages", "Admin", "InvitesPage.razor"]),
            ("Who is it for?", ["src", "PhotoLibrary.Web", "Pages", "Admin", "InvitesPage.razor"]),
            ("Cancel invite", ["src", "PhotoLibrary.Web", "Pages", "Admin", "InvitesPage.razor"]),
            ("Actions", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("Set storage limit", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("Turn off", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("Turn on", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("Reset password", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("Sign out of all phones", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("Delete account", ["src", "PhotoLibrary.Web", "Pages", "Admin", "UsersPage.razor"]),
            ("No limit", ["src", "PhotoLibrary.UI", "Admin", "AdminTexts.cs"]),
            ("Invite a family member", ["src", "PhotoLibrary.Web", "Pages", "Setup", "DoneStep.razor"]),
            ("Open the admin pages", ["src", "PhotoLibrary.Web", "Pages", "Setup", "DoneStep.razor"]),
            ("Show QR code", ["src", "PhotoLibrary.Web", "Pages", "ConnectPhonePage.razor"]),
            ("That was not me", ["src", "PhotoLibrary.Web", "Pages", "ConnectPhonePage.razor"]),
            ("Scan QR code", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "Connect.razor"]),
            ("Connect to your server", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "Connect.razor"]),
            ("Make a new account on this phone?", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "Connect.razor"]),
            ("Log out and continue", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "Connect.razor"]),
            ("Create your account", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "CreateAccount.razor"]),
            ("Your name", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "CreateAccount.razor"]),
            ("Create account", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "CreateAccount.razor"]),
            ("Change password", ["src", "PhotoLibrary.Mobile", "Components", "Pages", "Settings.razor"]),
        };

        foreach (var (text, file) in names)
        {
            Assert.Contains($"**{text}**", readme);
            Assert.True(RepoFiles.Read(file).Contains(text, StringComparison.Ordinal), $"\"{text}\" is not in {string.Join('/', file)}");
        }
    }

    [Fact]
    public void Readme_ConnectScreenWords_MatchTheApp()
    {
        // The two sentences on the phone's Connect screen (tags and ** removed) must be in the README word for word.
        var screen = RepoFiles.Read("src", "PhotoLibrary.Mobile", "Components", "Pages", "Connect.razor");
        var readme = Regex.Replace(Readme().Replace("**", ""), @"\s+", " ");

        foreach (var testId in new[] { "connect-new-member", "connect-another-phone" })
        {
            var match = Regex.Match(screen, $"data-testid=\"{testId}\">(.*?)</p>");
            Assert.True(match.Success, testId);
            var sentence = Regex.Replace(Regex.Replace(match.Groups[1].Value, "<[^>]+>", ""), @"\s+", " ").Trim();
            Assert.Contains(sentence, readme);
        }

        var all = Regex.Replace(screen, "<[^>]+>", "");
        Assert.Contains("invite QR code from the person who runs the server", all);
        Assert.Contains("choose Connect a phone", all);
    }

    [Fact]
    public void Readme_AdminStepWords_AreTheWizardsWords()
    {
        var adminStep = RepoFiles.Read("src", "PhotoLibrary.Web", "Pages", "Setup", "AdminStep.razor");

        Assert.Contains("This account is only for running the server.", adminStep);
        Assert.Contains("**This account is only for running the server.**", Readme());
        Assert.Contains("Choose a name like \"admin\"", adminStep);
        Assert.Contains("a name like `admin`", Readme());
    }

    [Fact]
    public void Readme_AdminOnThePhone_SaysWhatTheAppSays()
    {
        // The app's message for the admin account (the same words come from the server's 403).
        var message = RepoFiles.Read("src", "PhotoLibrary.UI", "Auth", "AuthSession.cs");

        Assert.Contains("This is the admin account. It is only for running the server on a computer.", message);
        Assert.Contains("The admin account does not work in the app. That is on purpose.", Readme());
        Assert.Contains("only for running the server", Readme());
    }

    [Fact]
    public void Readme_ChangePasswordWords_AreTheRealOnes()
    {
        var done = RepoFiles.Read("src", "PhotoLibrary.UI", "Account", "ChangePasswordState.cs");

        Assert.Contains("Your other phones and browsers are signed out.", done);
        Assert.Contains("Your other phones and browsers are signed out", Readme());
    }

    [Fact]
    public void Readme_Deleting_SaysOnlyAnEmptyAccountCanBeDeleted()
    {
        var readme = Readme();

        Assert.Contains("**no photos, no videos and nothing in the Trash**", readme);
        Assert.Contains("The admin can never delete somebody's photos", readme);
        Assert.Contains("only numbers and sizes", readme.Replace("**", ""));
    }

    // ---- finding the server again (task 4.9) ----

    [Fact]
    public void Readme_KeyChangedMessage_UsesTheWordsOfTheApp()
    {
        var texts = RepoFiles.Read("src", "PhotoLibrary.UI", "Connect", "ServerKeyTexts.cs");
        var readme = Readme();

        foreach (var words in new[] { "Your server's security key has changed.", "Type the address" })
        {
            Assert.Contains(words, texts);
            Assert.Contains($"**{words}**", readme);
        }
    }

    [Fact]
    public void Readme_MovingTheLibrary_CopiesTheServersKeyFileByItsRealName()
    {
        Assert.Contains("server-identity.key", RepoFiles.Read("src", "PhotoLibrary.Core", "Storage", "StorageLayout.cs"));
        Assert.Contains("server-identity.key /B /COPY:DATSO", Readme());
    }

    [Fact]
    public void Readme_SaysToOpenTheAppOnceAfterTheUpdate()
    {
        var readme = Readme().Replace("**", "");

        Assert.Contains("open the app once on each phone", readme);
        Assert.Contains("opened the app once after the update to 0.3.0 or newer", readme);
    }

    [Fact]
    public void Readme_SaysTheInstallerIsNotSigned_AndWhatToClick()
    {
        var readme = Readme();

        Assert.Contains("Windows protected your PC", readme);
        Assert.Contains("**More info**", readme);
        Assert.Contains("**Run anyway**", readme);
    }

    [Fact]
    public void Readme_ExplainsSmartAppControl_HowToCheckItHowToTurnItOffAndTheWarning()
    {
        var readme = Readme();

        Assert.Contains("Smart App Control", readme);
        Assert.Contains("**App & browser control**", readme);
        Assert.Contains("no \"Run anyway\"", readme);
        Assert.Contains("cannot turn Smart App Control on again", readme);
        Assert.Contains("Windows Defender", readme);
    }
}
