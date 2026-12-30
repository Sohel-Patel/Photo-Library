using System.Text;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The small pieces of the phone check 3.2 that need no phone: typing text, adb links, scanning files, reading the server log.</summary>
public sealed class PhoneConnectTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pl-phone-connect-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void TextForThePhoneKeyboard_IsInQuotes_AndSpacesBecomePercentS()
    {
        Assert.Equal("'my%sserver'", PhoneInput.EscapeText("my server"));
    }

    [Theory]
    [InlineData("a&b", "'a&b'")]
    [InlineData("(x);rm", "'(x);rm'")]
    [InlineData("127.0.0.1:5080", "'127.0.0.1:5080'")]
    [InlineData("not an address!", "'not%san%saddress!'")]
    public void SignsThatTheShellActsOn_AreSafeInsideTheQuotes(string typed, string expected)
    {
        Assert.Equal(expected, PhoneInput.EscapeText(typed));
    }

    [Fact]
    public void ASingleQuoteInTheText_IsEscaped()
    {
        Assert.Equal("'it'\\''s'", PhoneInput.EscapeText("it's"));
    }

    [Fact]
    public void TextThatAdbCannotType_IsRefused()
    {
        Assert.Throws<VisualCheckException>(() => PhoneInput.EscapeText("café"));
    }

    [Fact]
    public void ReverseLink_IsMadeAndRemoved()
    {
        Assert.Equal(["reverse", "tcp:51234", "tcp:5080"], PhoneInput.ReverseArguments(51234, 5080));
        Assert.Equal(["reverse", "--remove", "tcp:51234"], PhoneInput.RemoveReverseArguments(51234));
    }

    [Fact]
    public void PlainTokenInAFile_IsFound()
    {
        var files = Files(("shared_prefs/settings.xml", "<string name=\"token\">eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.abc</string>"));

        var problems = PhoneInput.FindSecrets(files, "secret-password");

        Assert.Single(problems);
        Assert.Contains("access token", problems[0]);
    }

    [Fact]
    public void TokenDataAsPlainJson_IsFound()
    {
        var files = Files(("files/tokens.json", "{\"AccessToken\":\"x\",\"RefreshToken\":\"y\"}"));

        Assert.NotEmpty(PhoneInput.FindSecrets(files, "secret-password"));
    }

    [Fact]
    public void ThePasswordInAFile_IsFound()
    {
        var files = Files(("shared_prefs/a.xml", "<string name=\"x\">my secret-password here</string>"));

        var problems = PhoneInput.FindSecrets(files, "secret-password");

        Assert.Contains(problems, problem => problem.Contains("password", StringComparison.Ordinal));
    }

    [Fact]
    public void EncryptedAndPlainSettings_HaveNothingWrong()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["shared_prefs/settings.xml"] = Encoding.UTF8.GetBytes("<string name=\"server.address\">http://127.0.0.1:5080/</string>"),
            ["shared_prefs/secure.xml"] = [0x8F, 0x02, 0xC3, 0x77, 0x10, 0xFE, 0x55, 0xA1], // not text: what the Keystore makes
        };

        Assert.Empty(PhoneInput.FindSecrets(files, "secret-password"));
    }

    [Fact]
    public void ProgramFilesOfTheDebugBuild_AreNotCountedAsAppData()
    {
        Assert.True(PhoneInput.IsDeploymentFile("files/.__override__/arm64-v8a/PhotoLibrary.UI.dll"));
        Assert.False(PhoneInput.IsDeploymentFile("shared_prefs/settings.xml"));
        Assert.False(PhoneInput.IsDeploymentFile("files/tokens.json"));
    }
    [Fact]
    public void FocusedWindow_IsTheAppsPackage()
    {
        var dump = "  mCurrentFocus=Window{a1b2c3 u0 com.suhel.photos/com.suhel.photos.MainActivity}\n";

        Assert.Equal("com.suhel.photos", PhoneInput.FocusedPackage(dump));
    }

    [Fact]
    public void FocusedWindow_OfAPasswordManagerSheet_IsNotTheApp()
    {
        var dump = "  mCurrentFocus=Window{d4e5f6 u0 com.samsung.android.samsungpass/com.samsung.android.autofill.SavePopup}\n";

        Assert.Equal("com.samsung.android.samsungpass", PhoneInput.FocusedPackage(dump));
    }

    [Theory]
    [InlineData("7", true)]   // the Oppo F19 Pro+: Stay awake is on for AC, USB and wireless
    [InlineData("2", true)]   // USB only (what the check sets itself)
    [InlineData("3", true)]
    [InlineData("1", false)]  // charger only: a PC's USB port may not count
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData("null", false)]
    public void StayAwakeSetting_SaysIfTheScreenStaysOnOverUsb(string setting, bool expected)
    {
        Assert.Equal(expected, PhoneInput.StayAwakeCoversUsb(setting + "\r\n"));
    }

    [Fact]
    public void KeyboardState_IsReadFromTheInputMethodDump()
    {
        Assert.True(PhoneInput.KeyboardShown("  mInputShown=true\n"));
        Assert.False(PhoneInput.KeyboardShown("  mInputShown=false\n"));
    }

    [Fact]
    public void RequestsInTheServerLog_AreReadInOrder_WithoutTheQuery()
    {
        var log = new[]
        {
            "[18:47:40 INF] Hosting started",
            "[18:47:46 INF] HTTP GET /api/v1/server/info responded 200 in 906.9 ms",
            "[18:48:52 INF] HTTP POST /api/v1/auth/login responded 200 in 530.4 ms",
            "[18:49:07 INF] HTTP GET /api/v1/assets?month=2026-12 responded 200 in 3.4 ms",
        };

        Assert.Equal(
            ["GET /api/v1/server/info", "POST /api/v1/auth/login", "GET /api/v1/assets"],
            PhoneConnectCheck.RequestsInLog(log));
    }

    [Fact]
    public void EmptyCopy_IsAnEmptyStorageFolder_InsideTheCheckFolder_AndCanBeDeleted()
    {
        var parent = Path.Combine(_folder, StorageCopy.ParentFolderName);

        var copy = StorageCopy.CreateEmpty(parent, StorageCopy.PrefixOfCheck32);

        Assert.Empty(Directory.EnumerateFileSystemEntries(copy.StorageRoot));
        Assert.Empty(StorageCopy.FindLeftovers(parent)); // in use by this "check": never a leftover (task 3.Rc-1)
        Assert.True(copy.Delete());
    }

    [Fact]
    public async Task HtmlTestServer_AnswersEveryAddressWithAnHtmlPage()
    {
        await using var server = HtmlTestServer.Start();
        using var http = new HttpClient();

        using var response = await http.GetAsync($"http://localhost:{server.Port}/api/v1/server/info");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<html>", body);
        Assert.Equal(1, server.Requests);
    }

    [Theory]
    [InlineData("  imeControlTarget\n    reason=Transition flags=3 display=0\n  mCurrentFocus=null", true)]
    [InlineData("  mCurrentFocus=Window{b46c31e u0 com.google.android.apps.nexuslauncher}", false)]
    [InlineData("", false)]
    public void StoppingTheApp_WaitsWhileAndroidIsStillClosingItsWindow(string dumpsysWindow, bool changing)
    {
        Assert.Equal(changing, PhoneApp.IsWindowChanging(dumpsysWindow));
    }

    private static Dictionary<string, byte[]> Files(params (string Name, string Content)[] files) =>
        files.ToDictionary(file => file.Name, file => Encoding.UTF8.GetBytes(file.Content));
}
