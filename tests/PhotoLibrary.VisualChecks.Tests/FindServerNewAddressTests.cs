using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The rules of check 4.9 Part B (task 4.9f): the PC's other address, the fakes, what counts as "the proof came first". No phone, no Administrator.</summary>
public sealed class FindServerNewAddressTests
{
    private static readonly AddressState Before = new("192.168.1.5", 24, "Enabled", "192.168.1.1", "192.168.1.1");

    private static string Script() =>
        File.ReadAllText(Path.Combine(LocalFolders.RepoRoot, "tools", "PhotoLibrary.VisualChecks", "Windows", "change-address.ps1"));

    // ---- the PC's address ----

    [Fact]
    public void ThePcIsClean_OnlyWhenEverythingIsAsBefore()
    {
        Assert.Empty(new AddressReport(Before, Before with { }, 0, "").NotPutBack());

        Assert.Single(new AddressReport(Before, Before with { Dhcp = "Disabled" }, 0, "").NotPutBack());
        Assert.Single(new AddressReport(Before, Before with { Address = "192.168.1.245" }, 0, "").NotPutBack());
        Assert.Single(new AddressReport(Before, null, 0, "").NotPutBack());
        Assert.Single(new AddressReport(Before, Before, 1, "").NotPutBack());
        Assert.Single(new AddressReport(Before, Before, 0, "netsh failed").NotPutBack());
    }

    [Fact]
    public void TheOtherAddress_IsInTheSameNetwork_AndNeverThePcsOwn()
    {
        var candidates = AddressChanger.Candidates("192.168.1.244").ToList();

        Assert.Equal("192.168.1.245", candidates[0]);
        Assert.DoesNotContain("192.168.1.244", candidates);
        Assert.All(candidates, address => Assert.StartsWith("192.168.1.", address, StringComparison.Ordinal));
    }

    [Fact]
    public void AnAddressOfAnotherDevice_IsNotFree()
    {
        const string arp = "Interface: 192.168.1.5 --- 0xb\r\n  Internet Address      Physical Address      Type\r\n  192.168.1.24          aa-bb-cc-dd-ee-ff     dynamic\r\n";

        Assert.True(AddressChanger.IsKnownNeighbour(arp, "192.168.1.24"));
        Assert.False(AddressChanger.IsKnownNeighbour(arp, "192.168.1.245"));
        Assert.False(AddressChanger.IsKnownNeighbour(arp, "192.168.1.2"));
    }

    [Fact]
    public void TheHelper_GetsPathsWithSpacesInQuotes()
    {
        var arguments = AddressChanger.BuildArguments("a b/x.ps1", 11, "192.168.1.245", "c d/server.exe", "e f", 42);

        Assert.Contains("-File \"a b/x.ps1\" -InterfaceIndex 11 -TestAddress 192.168.1.245 -ServerProgram \"c d/server.exe\" -Folder \"e f\" -CheckProcessId 42", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHelper_NeverTouchesThePcWithTheFamilysServer_AndAlwaysPutsTheAddressBack()
    {
        var script = Script();
        var refusal = script.IndexOf("This PC has a real PhotoLibrary installation", StringComparison.Ordinal);
        var last = script[script.LastIndexOf("finally {", StringComparison.Ordinal)..];

        Assert.InRange(refusal, 1, script.IndexOf("New-NetFirewallRule", StringComparison.Ordinal));
        Assert.Contains("if ($changed) { try { [void](Restore-Address)", last, StringComparison.Ordinal);
        Assert.Contains("Remove-NetFirewallRule", last, StringComparison.Ordinal);
        Assert.Contains("Get-Process -Id $CheckProcessId", script, StringComparison.Ordinal); // also when the check was killed
    }

    [Fact]
    public void TheTestsFirewallRule_HasTheSameLimitsAsTheInstallersRule()
    {
        var script = Script();

        Assert.Contains($"$ruleName = '{AddressChanger.RuleName}'", script, StringComparison.Ordinal);
        Assert.Contains("-Direction Inbound -Protocol UDP -LocalPort 5353 -Program $ServerProgram -Action Allow -Profile Private -RemoteAddress LocalSubnet", script, StringComparison.Ordinal);
    }

    // ---- what the phone sent first ----

    [Fact]
    public void TheProofCameFirst_WhenNothingOfAPhoneIsBeforeIt()
    {
        LoggedRequest info = new("GET", "/api/v1/server/info", 200), prove = new("POST", "/api/v1/server/prove", 200), refresh = new("POST", "/api/v1/auth/refresh", 200);

        Assert.True(PhoneBackupAccessCheck.StartsWithTheProof([prove, refresh], 0));
        Assert.True(PhoneBackupAccessCheck.StartsWithTheProof([info, prove, refresh], 1)); // the check's own "are you up?"

        Assert.False(PhoneBackupAccessCheck.StartsWithTheProof([info, prove], 0));
        Assert.False(PhoneBackupAccessCheck.StartsWithTheProof([refresh, prove], 1));
        Assert.False(PhoneBackupAccessCheck.StartsWithTheProof([info, info, prove], 1));
        Assert.False(PhoneBackupAccessCheck.StartsWithTheProof([info, refresh], 1)); // no proof at all
        Assert.False(PhoneBackupAccessCheck.StartsWithTheProof([], 1));
    }

    [Fact]
    public void TheSearchsLock_CountsOnlyWhileItIsHeld()
    {
        Assert.True(BackupServiceProbe.MulticastLockHeld("Multicast Locks held:\r\n    Multicaster{PhotoLibrary:find-server uid=10321}\r\n"));
        Assert.False(BackupServiceProbe.MulticastLockHeld("Multicast Locks held:\n    Multicaster{OtherApp uid=10400}\n"));
        Assert.False(BackupServiceProbe.MulticastLockHeld("Multicast Locks held:\nhistory: PhotoLibrary:find-server released\n"));
    }

    // ---- the fakes ----

    [Fact]
    public void TheFakesAnnouncement_LooksExactlyLikeARealOne()
    {
        var id = Guid.NewGuid();
        var own = IPAddress.Parse("192.168.1.5");

        Assert.Empty(MdnsListener.Problems(MdnsListenerTestsMessage(PretendAnnouncer.Build($"PhotoLibrary-{id.ToString("N")[..8]}", id, own, 5081, TimeSpan.FromSeconds(20))), id, 5081, [own]));
    }

    [Fact]
    public async Task AFake_CanPlayBackAnOldAnswer_ButOnlyToTheProofQuestion()
    {
        var old = Encoding.UTF8.GetBytes("{\"old\":true}");
        var asked = "";
        await using var fake = new PretendFoundServer(IPAddress.Loopback, Guid.NewGuid(), answer: body =>
        {
            asked = body;
            return Task.FromResult<byte[]?>(old);
        });
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{fake.Port}/") };

        var proof = await http.PostAsJsonAsync("api/v1/server/prove", new ServerProofRequest { Random = new byte[32] });
        var other = await http.GetAsync("api/v1/server/info");

        Assert.Equal(old, await proof.Content.ReadAsByteArrayAsync());
        Assert.Contains("random", asked, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task ACheckServer_DoesNotStartOnAPortThatIsInUse()
    {
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck38);
        try
        {
            var error = await Assert.ThrowsAsync<VisualCheckException>(() => CopyServer.StartAsync(LocalFolders.RepoRoot, copy, [], CancellationToken.None, port: port));

            Assert.Contains($"port {port}", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            copy.Delete();
        }
    }

    [Fact]
    public void TheFirstNewLogLine_IsNotLost()
    {
        string[] before = "a\nb\n".Split('\n'), now = "a\nb\nfirst\nsecond\n".Split('\n');

        Assert.Equal(["first", "second", ""], CopyServer.LinesAfter(before, now));
        Assert.Equal(["first", ""], CopyServer.LinesAfter([], "first\n".Split('\n')));
    }

    // ---- check 3.R: the message about the key ----

    [Fact]
    public void TheMessageCheck_ChangesOnlyTheSavedKeyAndItsNote()
    {
        const string saved = "<map>\n<string name=\"server.address\">http://192.168.1.5:5080/</string>\n<string name=\"server.key\">OLD</string>\n<boolean name=\"server.key-changed\" value=\"false\" />\n</map>";

        var changed = ScreenFitCheck.WithAnotherKey(saved, "NEW+/=");

        Assert.Equal(saved.Replace("OLD", "NEW+/=").Replace("\"false\"", "\"true\""), changed);
    }

    [Fact]
    public void TheInstalledServerBesideTheCheck_IsCountedAsOneMoreOtherServer()
    {
        Assert.Equal("1 other server", PhoneBackupAccessCheck.OtherServers(installedNeighbour: false));
        Assert.Equal("2 other server", PhoneBackupAccessCheck.OtherServers(installedNeighbour: true));
    }

    private static Makaretu.Dns.Message MdnsListenerTestsMessage(byte[] packet)
    {
        var message = new Makaretu.Dns.Message();
        message.Read(packet);
        return message;
    }
}
