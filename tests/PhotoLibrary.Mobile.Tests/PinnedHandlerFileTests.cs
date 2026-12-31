using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 5.4c: the Android part of the key check, read as text (no phone, no MAUI). The rules themselves are tested in PhotoLibrary.UI.Tests, and check
/// 5.4 Part A tries a wrong key on an emulator.
/// </summary>
public class PinnedHandlerFileTests
{
    private static string Handler => MobileProjectFiles.Read("Connect", "PinnedServerHandler.cs");

    [Fact]
    public void OnlyTheFirstCertificateCounts()
    {
        // The others are only what the server sends along: a stranger can send our public certificate there.
        Assert.Contains("chain[0].PublicKey?.GetEncoded()", Handler);
        Assert.Single(Regex.Matches(Handler, @"chain\["));
        Assert.Contains("throw new CertificateException(ServerKeyPin.WrongKeyText)", Handler);
    }

    [Fact]
    public void NameCheck_IsSwitchedOffInOnePlaceOnly()
    {
        Assert.Equal(["PinnedServerHandler.cs"], FilesWith("IHostnameVerifier"));
        Assert.Equal(["PinnedServerHandler.cs"], FilesWith("TrustManager"));
        Assert.Empty(FilesWith("ServerCertificateCustomValidationCallback")); // slow on Android (plan 5.4, section 12)
    }

    [Fact]
    public void OneSocketFactory_ForTheWholeLifeOfAHandler()
    {
        Assert.Contains("private readonly SSLSocketFactory _factory;", Handler);
        Assert.Matches(new Regex(@"ConfigureCustomSSLSocketFactory\([^)]*\) => _factory;"), Handler);
    }

    [Fact]
    public void PinnedHandler_IsUsedOnlyBehindTheRouter_AndFollowsNoRedirects()
    {
        var network = MobileProjectFiles.Read("Connect", "AppNetwork.cs");

        Assert.Contains("new ServerKeyRouter(CreatePlainHandler(), CreatePinnedHandler)", network);
        Assert.Contains("new PinnedServerHandler(isMyServer) { AllowAutoRedirect = false, UseCookies = false }", network);
        Assert.Equal(["AppNetwork.cs"], FilesWith("new PinnedServerHandler("));
    }

    [Fact]
    public void AddressKeyAndMark_AreSavedInOneStep()
    {
        var store = MobileProjectFiles.Read("Connect", "PreferencesServerStore.cs");

        Assert.DoesNotMatch(new Regex(@"Preferences\.Default\.(Set|Remove)"), store); // that would write each value for itself
        Assert.Contains("_editor.Commit()", store);
        Assert.DoesNotContain(".Apply()", store); // it returns before the file is written
        Assert.DoesNotContain("Remove(MarkKey", store); // nothing takes the mark away
    }

    [Fact]
    public void Connector_KnowsWhichServersAreEncryptedOnly()
    {
        Assert.Matches(new Regex(@"new ServerConnector\([\s\S]{0,260}GetRequiredService<ServerConnection>\(\)"), MobileProjectFiles.Read("MauiProgram.cs"));
    }

    [Fact]
    public void ReleaseApp_NeverMayUseAPlainConnection_AndTheDebugAppOnlyToItself()
    {
        var source = MobileProjectFiles.Read("MauiProgram.cs").ReplaceLineEndings("\n");

        Assert.Matches(new Regex(@"#if DEBUG\n[^\n]*\n\s*Func<Uri, bool>\? mayStayPlain = address => address\.IsLoopback;\n#else\n\s*Func<Uri, bool>\? mayStayPlain = null;"), source);
        Assert.Matches(new Regex(@"new ServerConnector\([\s\S]{0,400}mayStayPlain\)\)"), source);
    }

    private static List<string?> FilesWith(string text) =>
        [.. Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains(text, StringComparison.Ordinal))
            .Select(Path.GetFileName)];
}
