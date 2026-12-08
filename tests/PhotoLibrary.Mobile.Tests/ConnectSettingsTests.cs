using System.Xml.Linq;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.2: the settings that keep the login and the home-network rule safe. Like the other tests of this project they read
/// the app's files as text: they need no phone and no MAUI. (The rules themselves are tested in PhotoLibrary.UI.Tests.)
/// </summary>
public class ConnectSettingsTests
{
    [Fact]
    public void PlainHttp_IsAllowedOnlyThroughTheNetworkSettingFile()
    {
        var manifest = MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml");
        var config = XDocument.Load(MobileProjectFiles.PathTo("Platforms", "Android", "Resources", "xml", "network_security_config.xml"));
        var baseConfig = config.Root!.Element("base-config")!;

        Assert.Contains("android:networkSecurityConfig=\"@xml/network_security_config\"", manifest);
        Assert.Equal("true", (string?)baseConfig.Attribute("cleartextTrafficPermitted")); // the app keeps the home-network rule itself
        Assert.Equal(["system"], baseConfig.Descendants("certificates").Select(c => (string?)c.Attribute("src"))); // no user certificates
    }

    [Fact]
    public void Tokens_AreKeptInSecureStorage_NeverInPreferences()
    {
        var tokens = MobileProjectFiles.Read("Auth", "SecureTokenStore.cs");
        var server = MobileProjectFiles.Read("Connect", "PreferencesServerStore.cs");

        Assert.Contains("SecureStorage.Default", tokens);
        Assert.DoesNotContain("Preferences.Default", tokens);
        Assert.DoesNotContain("StoredTokens", server); // the address file never holds a token
        Assert.DoesNotContain("SecureStorage", server);
    }

    [Fact]
    public void AppRequests_GoThroughTheHomeNetworkAndIdentityChain()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        // Both HttpClients (login and pages) are built from the same chain; nothing else creates an HttpClient.
        Assert.Contains("ServerHandlers.Create(", program);
        Assert.DoesNotContain("new HttpClient()", program);
        Assert.Contains("private static HttpClient NewPageClient(", program); // the clients are made here, as "new(NewChain(...))"
        Assert.Contains("private static HttpClient NewClient(", program);
        var sourceFiles = Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.*", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.EndsWith("MauiProgram.cs", StringComparison.Ordinal))
            .ToList();
        Assert.DoesNotContain(sourceFiles, file => File.ReadAllText(file).Contains("new HttpClient(", StringComparison.Ordinal));
    }

    [Fact]
    public void TheHandlerThatSends_DoesNotFollowRedirects()
    {
        // A home server could answer "go to http://some-internet-address"; a followed redirect would skip the home-network rule.
        var network = MobileProjectFiles.Read("Connect", "AppNetwork.cs");

        Assert.Contains("AllowAutoRedirect = false", network);
    }

    [Fact]
    public void TheHandlerThatSends_TurnsAndroidNetworkErrorsIntoHttpRequestExceptions()
    {
        // Found on the real phone: a cut connection is a Java IOException there, and the app showed "unhandled error".
        var network = MobileProjectFiles.Read("Connect", "AppNetwork.cs");

        Assert.Contains("new NetworkFailureHandler", network);
    }

    [Fact]
    public void NetworkChangeAndComingBack_MakeTheAppAskTheServerWhoItIsAgain()
    {
        // Café Wi-Fi can hand out the home IP address. After a network change, or the app coming back, the next request
        // asks server/info and compares the ServerId first (ServerTrust.Reset makes the old "yes" invalid).
        var app = MobileProjectFiles.Read("App.xaml.cs");

        // Since task 3.4c both handlers also tell the status watch (see ServerStatusScreensTests); the Reset stays in both.
        Assert.Matches(@"ConnectivityChanged \+= \(_, _\) =>\s*\{\s*_trust\.Reset\(\);", app);
        Assert.Matches(@"window\.Resumed \+= \(_, _\) =>\s*\{\s*_trust\.Reset\(\);", app);
    }

    [Fact]
    public void TheAppGate_StartsOnTheScreenThatTheStartRulesChose_AndListensForAnotherServer()
    {
        var gate = MobileProjectFiles.Read("Components", "AppGate.razor");

        Assert.Contains("Start.DecideAsync", gate);
        Assert.Contains("Trust.DifferentServerFound +=", gate);
        Assert.Contains("Trust.DifferentServerFound -=", gate);
    }
}
