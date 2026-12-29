using System.Net;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 4.9d: the phone finds its own server at a new address, and when it looks (and when it does not).</summary>
public sealed class ServerFinderTests
{
    private const string NewAddress = "http://192.168.1.33:5080/";

    [Fact]
    public async Task SameServerAtANewAddress_IsSaved_AndTheLoginStays()
    {
        using var phone = await FinderTestApp.StartAsync();
        var before = phone.Saved;
        var tokens = await phone.App.TokenStore.ReadAsync(CancellationToken.None);
        var cameBack = 0;
        phone.Watch.CameBackOnline += () => cameBack++;
        var server = phone.AddComputer();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));

        await phone.SearchAsync();

        Assert.Equal(before with { Address = new Uri(NewAddress) }, phone.Saved); // the id, the name and the key stay
        Assert.Equal(tokens, await phone.App.TokenStore.ReadAsync(CancellationToken.None));
        Assert.Equal(ServerStatus.On, phone.Watch.Status);
        Assert.Equal(1, cameBack); // the grids load again by themselves
        Assert.All(server.Seen, request => Assert.False(request.HasLogin)); // the search itself never sent a login
        Assert.Equal("Server search: found", Assert.Single(phone.Log));
        Assert.Empty(phone.DifferentServerMessages);
        Assert.False(phone.Discovery.IsListening);
    }

    [Fact]
    public async Task AnotherServerId_IsIgnored()
    {
        using var phone = await FinderTestApp.StartAsync();
        var other = phone.AddComputer();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33", id: ConnectTestApp.OtherServerId.ToString("N")));

        await phone.SearchAsync();

        Assert.Empty(other.Seen);
        await phone.AssertNothingChangedAsync();
    }

    [Fact]
    public async Task NoPublicKeyYet_NoSearch()
    {
        using var phone = await FinderTestApp.StartAsync(withKey: false);
        phone.AddComputer();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));

        await phone.SearchAsync();

        Assert.Equal(0, phone.Discovery.Searches);
    }

    [Fact]
    public async Task PublicKey_IsTakenOnlyFromTheSavedAddress()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));
        await phone.SearchAsync();

        var asked = phone.Server.Uris.Where(uri => uri.AbsolutePath == "/api/v1/server/key").ToList();
        Assert.Equal([FinderTestApp.HomeHost], asked.Select(uri => uri.Authority)); // once per app start, and never at the found address
    }

    [Fact]
    public async Task PublicKey_IsAskedAgain_WhenAnOldServerWasUpdatedMeanwhile()
    {
        using var phone = await FinderTestApp.StartAsync(withKey: false);
        phone.Server.PublicKey = phone.ServerKey.ExportSubjectPublicKeyInfo(); // the update

        phone.Watch.Pause();
        await phone.Watch.Resume(); // the app comes back to the screen
        await phone.Keeper.LastQuestion;

        Assert.Equal(Convert.ToBase64String(phone.Server.PublicKey), phone.Saved.PublicKey);
    }

    [Fact]
    public async Task PublicKey_ThatIsNoKey_IsNotSaved()
    {
        using var phone = await FinderTestApp.StartAsync(withKey: false);
        phone.Server.PublicKey = [1, 2, 3];

        await phone.Watch.Resume();
        await phone.Keeper.LastQuestion;

        Assert.Null(phone.Saved.PublicKey);
    }

    [Theory]
    [InlineData("https://192.168.1.20:5080/")]
    [InlineData("http://photos.home:5080/")]
    public async Task HttpsAddress_IsNeverReplaced(string address)
    {
        using var phone = await StartAtAsync(address);
        phone.AddComputer();
        phone.Server.IsDown = true;
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));

        await phone.SearchAsync();

        Assert.Equal(0, phone.Discovery.Searches);
        Assert.Equal(address, phone.Saved.Address.AbsoluteUri);
    }

    [Fact]
    public async Task TwoRunningCopies_ChangeNothing()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer("192.168.1.33:5080");
        phone.AddComputer("192.168.1.34:5080"); // a copy of the library on another PC: the same id and key, another start number
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.AddRange([PretendAnnouncement.At("192.168.1.33"), PretendAnnouncement.At("192.168.1.34")]);

        await phone.SearchAsync();

        await phone.AssertNothingChangedAsync();
        Assert.False(phone.Saved.KeyChanged);
        Assert.Equal("Server search: two running copies, nothing changed", Assert.Single(phone.Log));
    }

    [Fact]
    public async Task OneServerWithTwoAddresses_IsNoSecondCopy()
    {
        using var phone = await FinderTestApp.StartAsync();
        var start = new byte[16];
        foreach (var host in new[] { "192.168.1.33:5080", "192.168.1.34:5080" }) // Wi-Fi and cable of the same PC
        {
            var computer = new PretendComputer(IPEndPoint.Parse(host), phone.ServerKey, FakeServer.DefaultServerId) { StartNumber = start };
            phone.Server.Computers[host] = new HttpMessageInvoker(computer);
        }

        phone.HomeServerIsOff();
        phone.Discovery.Announcements.AddRange([PretendAnnouncement.At("192.168.1.33"), PretendAnnouncement.At("192.168.1.34")]);

        await phone.SearchAsync();

        Assert.Contains(phone.Saved.Address.AbsoluteUri, new[] { NewAddress, "http://192.168.1.34:5080/" });
    }

    [Fact]
    public async Task NothingFound_StaysOff()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();

        await phone.SearchAsync();

        Assert.Equal(ServerStatus.Off, phone.Watch.Status);
        Assert.StartsWith("Server is off", phone.Watch.Text);
        await phone.AssertNothingChangedAsync();
        Assert.Equal("Server search: not found", Assert.Single(phone.Log));
    }

    [Fact]
    public async Task ServerThatIsNotReady_IsNotSaved()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer().InfoServerId = ConnectTestApp.OtherServerId;
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));

        await phone.SearchAsync();

        await phone.AssertNothingChangedAsync();
        Assert.Contains("1 not ready", Assert.Single(phone.Log));
    }

    // ---------- When ----------

    [Fact]
    public async Task NoSearchWhileTheServerAnswers()
    {
        using var phone = await FinderTestApp.StartAsync();

        await phone.SearchAsync();
        await phone.PassAsync(TimeSpan.FromMinutes(3));

        Assert.Equal(0, phone.Discovery.Searches);
    }

    [Fact]
    public async Task NoSearchInTheBackground()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        phone.Watch.Pause(); // the Home key

        await phone.App.Trust.CheckNowAsync(CancellationToken.None);
        await phone.FinishSearchAsync();
        await phone.PassAsync(TimeSpan.FromMinutes(2));
        Assert.Equal(0, phone.Discovery.Searches);

        // Only a running backup that waits for the server may look with the screen off.
        phone.Backup.IsWaitingForServer = true;
        await phone.App.Trust.CheckNowAsync(CancellationToken.None);
        await phone.FinishSearchAsync();
        Assert.Equal(1, phone.Discovery.Searches);
    }

    [Fact]
    public async Task NoSearchAnyMore_AfterTheAppLeftTheScreen()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        await phone.SearchAsync();

        phone.Watch.Pause();
        await phone.PassAsync(TimeSpan.FromMinutes(3));

        Assert.Equal(1, phone.Discovery.Searches);
    }

    [Fact]
    public async Task NoSearchOnMobileDataOrVpn()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        phone.Wifi.Now = null; // this is what the phone says for both

        await phone.SearchAsync();

        Assert.Equal(0, phone.Discovery.Searches);
    }

    [Fact]
    public async Task NoSearchWhenNobodyIsLoggedIn()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        await phone.App.Session.ForgetLocallyAsync(CancellationToken.None);

        await phone.App.Trust.CheckNowAsync(CancellationToken.None);
        await phone.FinishSearchAsync();

        Assert.Equal(0, phone.Discovery.Searches);
    }

    [Fact]
    public async Task SearchesAtMostOncePerMinute()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();

        await phone.PassAsync(TimeSpan.FromSeconds(31)); // the regular check misses the server: the first search, at once
        Assert.Equal(1, phone.Discovery.Searches);

        await phone.PassAsync(TimeSpan.FromSeconds(50)); // more checks, no search yet
        Assert.Equal(1, phone.Discovery.Searches);

        await phone.PassAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(2, phone.Discovery.Searches);

        await phone.PassAsync(TimeSpan.FromSeconds(180));
        Assert.Equal(5, phone.Discovery.Searches);
    }

    [Fact]
    public async Task SearchesAtMostOncePerMinute_AlsoWhenThePhoneIsBusy()
    {
        // The test above failed once in a full test run: its helper waited a fixed 2 ms of real time after each clock step, and on a busy PC the
        // search had not started yet when the test counted. Here every search starts 50 ms late on purpose; the helper waits for the search itself.
        using var phone = await FinderTestApp.StartAsync();
        phone.Discovery.SlowStart = TimeSpan.FromMilliseconds(50);
        phone.HomeServerIsOff();

        await phone.PassAsync(TimeSpan.FromSeconds(31));
        Assert.Equal(1, phone.Discovery.Searches);

        await phone.PassAsync(TimeSpan.FromSeconds(50));
        Assert.Equal(1, phone.Discovery.Searches);

        await phone.PassAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(2, phone.Discovery.Searches);
    }

    [Fact]
    public async Task CheckNow_SearchesAtOnce_ButNeverTwoAtTheSameTime()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        await phone.SearchAsync();

        await phone.Watch.CheckNowAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.Equal(2, phone.Discovery.Searches);

        await phone.Watch.CheckNowAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.Equal(2, phone.Discovery.Searches); // the running one goes on
    }

    [Fact]
    public async Task TheServerComesBackAtItsOldAddress_TheSearchStops()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        phone.AddComputer();
        await phone.Watch.CheckNowAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.True(phone.Discovery.IsListening);

        phone.Server.UnreachableHosts.Clear();
        await phone.Watch.CheckNowAsync(CancellationToken.None);
        await Task.Delay(50);

        Assert.False(phone.Discovery.IsListening);
        Assert.True(phone.Finder.LastSearch.IsCompleted);
        await phone.AssertNothingChangedAsync();
    }

    // ---------- Things that change during a search ----------

    [Fact]
    public async Task WifiChangedDuringTheSearch_SavesNothing()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));
        phone.Discovery.OnListen = () => phone.Wifi.Now = phone.Wifi.Now! with { NetworkId = 101 }; // the same numbers, but another Wi-Fi

        await phone.SearchAsync();

        await phone.AssertNothingChangedAsync();
    }

    [Fact]
    public async Task PersonTypedAnAddressMeanwhile_WinsOverTheSearch()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));
        await phone.Watch.CheckNowAsync(CancellationToken.None);
        await Task.Delay(50);

        await phone.App.Connection.SaveAsync(phone.Saved with { Address = new Uri("http://192.168.1.44:5080/") }, CancellationToken.None);
        await phone.FinishSearchAsync();

        Assert.Equal("http://192.168.1.44:5080/", phone.Saved.Address.AbsoluteUri);
    }

    // ---------- Another PhotoLibrary server at the old address ----------

    [Fact]
    public async Task DifferentServerAtTheOldAddress_SearchesFirst_ThenConnectScreen()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.Server.ServerIdByHost[FinderTestApp.HomeHost] = ConnectTestApp.OtherServerId;

        var start = await phone.App.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Home, start.Page); // not yet the Connect screen
        Assert.False(start.ServerReachable);
        Assert.Empty(phone.DifferentServerMessages);
        Assert.Equal(ServerStatus.Off, phone.Watch.Status);

        await phone.FinishSearchAsync();
        Assert.Equal(1, phone.Discovery.Searches);
        Assert.Equal(ConnectTexts.NotTheServerYouLoggedInTo(new Uri(ConnectTestApp.HomeAddress)), Assert.Single(phone.DifferentServerMessages));
        await phone.AssertNothingChangedAsync();
    }

    [Fact]
    public async Task DifferentServer_ShortlyAfterASearch_WaitsForTheNextSearch_ThenConnectScreen()
    {
        // Found by check 4.9 Part C in gate 4.9f: the regular check met the other server less than a minute after the last search.
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        await phone.SearchAsync();
        phone.Server.UnreachableHosts.Clear();
        phone.Server.ServerIdByHost[FinderTestApp.HomeHost] = ConnectTestApp.OtherServerId;

        await phone.PassAsync(TimeSpan.FromSeconds(31)); // a regular check, too early for a new search
        Assert.Equal(1, phone.Discovery.Searches);
        Assert.Empty(phone.DifferentServerMessages);
        Assert.Equal(ServerStatus.Off, phone.Watch.Status);

        await phone.PassAsync(TimeSpan.FromSeconds(32)); // the minute is over: the search, and only then the message
        Assert.Equal(2, phone.Discovery.Searches);
        Assert.Single(phone.DifferentServerMessages);
        await phone.AssertNothingChangedAsync();
    }

    [Fact]
    public async Task DifferentServerAtTheOldAddress_AndOursAtANewOne_IsFoundWithoutAMessage()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.Server.ServerIdByHost[FinderTestApp.HomeHost] = ConnectTestApp.OtherServerId;
        phone.AddComputer();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));
        var tokensBefore = phone.Server.RequestsWithToken;

        await phone.SearchAsync();

        Assert.Equal(NewAddress, phone.Saved.Address.AbsoluteUri);
        Assert.Empty(phone.DifferentServerMessages);
        Assert.Equal(tokensBefore, phone.Server.RequestsWithToken); // the stranger got no login
        Assert.Equal(ServerStatus.On, phone.Watch.Status);
    }

    [Fact]
    public async Task DifferentServerAtTheOldAddress_WhenNoSearchIsPossible_GoesToTheConnectScreenAtOnce()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.Wifi.Now = null;
        phone.Server.ServerIdByHost[FinderTestApp.HomeHost] = ConnectTestApp.OtherServerId;

        var start = await phone.App.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Connect, start.Page);
        Assert.Single(phone.DifferentServerMessages);
    }

    private static async Task<FinderTestApp> StartAtAsync(string address)
    {
        var phone = await FinderTestApp.StartAsync();
        phone.App.Resolver.Names["photos.home"] = [IPAddress.Parse("192.168.1.20")];
        await phone.App.Connection.SaveAsync(phone.Saved with { Address = new Uri(address) }, CancellationToken.None);
        return phone;
    }
}
