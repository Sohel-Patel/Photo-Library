using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 4.9d: the Android part of "find the server at a new address". The app's files are read as text (no phone, no MAUI); the rules themselves are
/// tested in PhotoLibrary.UI.Tests, and check 4.9 Part C tries the refusals on an emulator.
/// </summary>
public class FindServerTests
{
    private const string DebugFile = "DebugAnnouncementFile.cs";

    private static string Discovery => MobileProjectFiles.Read("Platforms", "Android", "Connect", "AndroidServerDiscovery.cs");

    private static string Program => MobileProjectFiles.Read("MauiProgram.cs");

    [Fact]
    public void Manifest_HasTheMulticastPermission()
    {
        Assert.Contains("android.permission.CHANGE_WIFI_MULTICAST_STATE", MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml"));
    }

    [Fact]
    public void MulticastLock_IsAlwaysLetGo()
    {
        var code = Discovery;
        var start = code.IndexOf("finally", StringComparison.Ordinal);

        Assert.True(start > code.IndexOf("multicast?.Acquire()", StringComparison.Ordinal), "the lock must be taken before the finally");
        Assert.Matches(new Regex(@"finally[\s\S]+multicast\.Release\(\)"), code);
        Assert.Single(Regex.Matches(code, @"\.Acquire\(\)"));

        // "try" comes before the lock is taken: an error right after it still reaches the finally.
        Assert.True(code.IndexOf("try", code.IndexOf("CreateMulticastLock", StringComparison.Ordinal), StringComparison.Ordinal)
            < code.IndexOf("multicast?.Acquire()", StringComparison.Ordinal));
    }

    [Fact]
    public void NothingElseOfTheApp_TakesAMulticastLock()
    {
        Assert.Equal(["AndroidServerDiscovery.cs"], AppCode().Where(file => File.ReadAllText(file).Contains("CreateMulticastLock", StringComparison.Ordinal)).Select(Path.GetFileName));
    }

    [Fact]
    public void ProofQuestion_GoesStraightToTheNetwork_WithNoLoginInReach()
    {
        // new ServerProofQuestion(<the bare network handler>, ...): not a page client, not the chain of the saved server.
        Assert.Matches(new Regex(@"new ServerProofQuestion\(\s*services\.GetRequiredService<HttpMessageHandler>\(\)"), Program);
    }

    [Fact]
    public void KeyKeeper_UsesThePageClient_SoTheKeyComesFromTheSavedServerOnly()
    {
        Assert.Matches(new Regex(@"new ServerKeyKeeper\([\s\S]{0,400}NewPageClient\(services\)"), Program);
    }

    [Fact]
    public void Finder_IsMadeWithTheApp()
    {
        // Nobody asks for the finder later: without this it would never exist.
        Assert.Contains("ServerFinder finder", MobileProjectFiles.Read("App.xaml.cs"));
        Assert.Contains("ServerKeyKeeper keys", MobileProjectFiles.Read("App.xaml.cs"));
    }

    [Fact]
    public void ChangedKeyBox_IsOnTheTabPages_AndOpensTheConnectScreen()
    {
        var layout = MobileProjectFiles.Read("Components", "Layout", "TabsLayout.razor");

        Assert.Contains("<ServerKeyChangedBox OnTypeAddress=\"TypeAddress\" />", layout);
        Assert.Matches(new Regex(@"void TypeAddress\(\)[\s\S]+NavigateTo\(""connect"""), layout);
    }

    [Fact]
    public void ChangedKeyBox_DoesNotPushTheWholePageDown()
    {
        // Found by check 3.R in gate 4.9f: the box's margin of 16 px leaked out above the page.
        Assert.Matches(new Regex(@"\.tabs-page \{[^}]*display: flow-root;"), MobileProjectFiles.Read("wwwroot", "app.css"));
    }

    [Fact]
    public void Wifi_WithAVpn_CountsAsNoWifi()
    {
        var wifi = MobileProjectFiles.Read("Platforms", "Android", "Connect", "AndroidCurrentWifi.cs");

        Assert.Contains("!capabilities.HasTransport(TransportType.Wifi)", wifi);
        Assert.Contains("capabilities.HasTransport(TransportType.Vpn)", wifi);
        Assert.Contains("connectivity?.ActiveNetwork", wifi); // the network that requests really take
    }

    [Fact]
    public void SavedKey_IsKeptWithTheServer_AndDeletedWithIt()
    {
        var store = MobileProjectFiles.Read("Connect", "PreferencesServerStore.cs");

        Assert.Contains("preferences.Set(PublicKeyKey", store);
        Assert.Contains("preferences.Set(KeyChangedKey", store);
        Assert.Contains("preferences.Remove(PublicKeyKey)", store);
        Assert.Contains("preferences.Remove(KeyChangedKey)", store);
    }

    [Fact]
    public void NewAddressOfTheSameServer_DoesNotMakeTheBackupForgetWhoIsLoggedIn()
    {
        var account = MobileProjectFiles.Read("Platforms", "Android", "Backup", "BackupSmallParts.cs");

        Assert.Contains("_connection.Changed += OnConnectionChanged", account);
        Assert.Matches(new Regex(@"void OnConnectionChanged\(\)\s*\{\s*if \(.+target\.ServerId\)\s*\{\s*return;"), account);
    }

    // ---------- The Debug-only pretend announcements ----------

    [Fact]
    public void PretendAnnouncements_AreOneWholeFileInsideDebugOnly()
    {
        var lines = MobileProjectFiles.Read("Connect", DebugFile).Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();

        Assert.Equal("#if DEBUG", lines[0]);
        Assert.Equal("#endif", lines[^1]);
        Assert.Single(lines, l => l.StartsWith("#if", StringComparison.Ordinal));
        Assert.Single(lines, l => l.StartsWith("#endif", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("#el", StringComparison.Ordinal));
    }

    [Fact]
    public void PretendAnnouncements_AreUsedOnlyInDebugBuilds()
    {
        Assert.Contains("new DebugAnnouncementFile(", Program);
        foreach (var file in AppCode().Where(file => !file.EndsWith(DebugFile, StringComparison.Ordinal)))
        {
            var release = DebugBlocks.WithoutDebugCode(File.ReadAllText(file));
            Assert.DoesNotContain("DebugAnnouncementFile", release);
            Assert.DoesNotContain("pretend-announcements", release);
        }
    }

    [Fact]
    public void PretendAnnouncements_ReplaceOnlyTheListening()
    {
        // The file may only be a "discovery": the Wi-Fi, the signature check and the rules have no Debug version.
        var file = MobileProjectFiles.Read("Connect", DebugFile);
        Assert.Contains(": IServerDiscovery", file);
        Assert.DoesNotContain("ICurrentWifi", file);
        Assert.DoesNotContain("IServerProofChecker", file);

        var release = DebugBlocks.WithoutDebugCode(Program);
        Assert.Contains("IServerProofChecker, EcdsaProofChecker", release);
        Assert.Contains("ICurrentWifi, AndroidCurrentWifi", release);
        Assert.Contains("IServerDiscovery, AndroidServerDiscovery", release);
    }

    private static IEnumerable<string> AppCode() =>
        Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor")
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}
