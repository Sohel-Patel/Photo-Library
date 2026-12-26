using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Task 4.9d: somebody on the home network tries to make the phone trust the wrong computer. In every test the saved address must stay the same, and
/// the fake computer must get nothing except the proof question: no login, no other request.
/// </summary>
public sealed class ServerFinderAttackTests
{
    private static readonly IPAddress HomeIp = IPAddress.Parse("192.168.1.20");

    // ---------- A fake server with a copied id ----------

    [Fact]
    public async Task CopiedId_WithoutAProof_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var fake = phone.AddComputer();
        fake.Prove = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        Assert.Single(fake.Seen);
        await phone.AssertNothingChangedAsync(fake);
        Assert.False(phone.Saved.KeyChanged);
    }

    [Theory]
    [InlineData("""{"signature":"AAAA","startNumber":"AAAA"}""")] // too short
    [InlineData("""{"signature":null,"startNumber":null}""")]
    [InlineData("null")]
    [InlineData("<html>a web page</html>")]
    [InlineData("")]
    public async Task CopiedId_WithANonsenseAnswer_IsRefused(string answer)
    {
        using var phone = await FinderTestApp.StartAsync();
        var fake = phone.AddComputer();
        fake.Prove = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, new MediaTypeHeaderValue("application/json")) });

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(fake);
        Assert.False(phone.Saved.KeyChanged);
    }

    [Fact]
    public async Task ProofAnswer_ThatIsTooBig_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var fake = phone.AddComputer();
        fake.Prove = async (random, _) =>
        {
            var good = await fake.Signed(random).Content.ReadAsStringAsync(CancellationToken.None);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(good + new string(' ', ServerProofQuestion.MaxAnswerBytes)) };
        };

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(fake);
    }

    [Fact]
    public async Task CopiedId_SignedWithAnotherKey_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var fake = phone.AddComputer(key: otherKey);

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        Assert.Single(fake.Seen);
        await phone.AssertNothingChangedAsync(fake);
    }

    // ---------- A passed-on or old proof ----------

    [Fact]
    public async Task ProofPassedOnFromTheRealServer_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var real = phone.AddComputer("192.168.1.40:5080"); // the real server is at a place that the phone does not hear about
        var fake = phone.AddComputer();
        fake.Prove = (random, _) => Task.FromResult(real.Signed(random)); // the fake asks the real server and passes its answer on

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(fake);
    }

    [Fact]
    public async Task OldProof_PlayedBack_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var fake = phone.AddComputer();
        var oldRandom = RandomNumberGenerator.GetBytes(32);
        fake.Prove = (_, _) => Task.FromResult(fake.Signed(oldRandom)); // right key, right address, but for an earlier question

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(fake);
    }

    [Fact]
    public async Task ProofThatComesTooLate_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var slow = phone.AddComputer();
        slow.Prove = async (random, _) =>
        {
            await Task.Delay(ServerProofQuestion.AnswerLimit + TimeSpan.FromSeconds(1), phone.App.Clock, CancellationToken.None);
            return slow.Signed(random); // a right proof, but after the limit
        };

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(slow);
        Assert.Contains("1 no proof", Assert.Single(phone.Log));
    }

    [Fact]
    public async Task RandomNumber_IsNeverUsedTwice()
    {
        using var phone = await FinderTestApp.StartAsync();
        var first = phone.AddComputer("192.168.1.33:5080");
        var second = phone.AddComputer("192.168.1.34:5080");
        first.Prove = second.Prove = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.AddRange([PretendAnnouncement.At("192.168.1.33"), PretendAnnouncement.At("192.168.1.34")]);

        await phone.SearchAsync();
        await phone.SearchAsync();

        var all = first.Randoms.Concat(second.Randoms).Select(Convert.ToHexString).ToList();
        Assert.Equal(4, all.Count);
        Assert.Equal(4, all.Distinct().Count());
        Assert.All(all, random => Assert.Equal(64, random.Length));
    }

    // ---------- A proof for another address or port ----------

    [Fact]
    public async Task ProofForAnotherAddress_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var fake = phone.AddComputer();
        fake.Prove = (random, _) => Task.FromResult(fake.Signed(random, address: HomeIp));

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(fake);
    }

    [Fact]
    public async Task ProofForAnotherPort_IsRefused()
    {
        using var phone = await FinderTestApp.StartAsync();
        var fake = phone.AddComputer();
        fake.Prove = (random, _) => Task.FromResult(fake.Signed(random, port: 5081));

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        await phone.AssertNothingChangedAsync(fake);
    }

    // ---------- Public and foreign addresses: they are not asked at all ----------

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("100.64.0.9")] // the network of an internet provider
    [InlineData("203.0.113.9")]
    public Task PublicAddress_IsNeverAsked(string address) => AssertNeverAskedAsync(address);

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("192.168.1.50")] // the phone's own address
    public Task Loopback_IsNeverAsked(string address) => AssertNeverAskedAsync(address);

    [Theory]
    [InlineData("192.168.2.33")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.5")]
    [InlineData("192.168.1.0")] // the network itself
    [InlineData("192.168.1.255")] // everybody on it
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.251")]
    [InlineData("fd00::33")]
    [InlineData("fe80::33")]
    public Task AddressOfAnotherNetwork_IsNeverAsked(string address) => AssertNeverAskedAsync(address);

    [Fact]
    public Task PublicAddress_IsNeverAsked_AlsoWhenTheWifiItselfIsPublic() =>
        AssertNeverAskedAsync("8.8.8.8", new WifiNetwork(IPAddress.Parse("8.8.8.50"), 24, 100));

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(-1)]
    public Task StrangeNetworkSize_MeansNothingIsAsked(int prefix) =>
        AssertNeverAskedAsync("192.168.1.33", new WifiNetwork(IPAddress.Parse("192.168.1.50"), prefix, 100));

    [Fact]
    public async Task LinkLocal_OnlyOnALinkLocalWifi()
    {
        await AssertNeverAskedAsync("169.254.7.7");

        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer("169.254.7.7:5080");
        phone.Wifi.Now = new WifiNetwork(IPAddress.Parse("169.254.1.1"), 16, 100);

        await SearchOffAsync(phone, PretendAnnouncement.At("169.254.7.7"));

        Assert.Equal("http://169.254.7.7:5080/", phone.Saved.Address.AbsoluteUri);
    }

    // ---------- Broken announcements ----------

    public static TheoryData<string> BrokenKinds => [.. Broken.Keys];

    private static readonly Dictionary<string, Func<IFoundAnnouncement>> Broken = new()
    {
        ["no name"] = () => PretendAnnouncement.At("192.168.1.33", name: null!),
        ["another name"] = () => PretendAnnouncement.At("192.168.1.33", name: "Printer"),
        ["a name that is too long"] = () => PretendAnnouncement.At("192.168.1.33", name: "PhotoLibrary-" + new string('1', 51)),
        ["odd characters in the name"] = () => PretendAnnouncement.At("192.168.1.33", name: "PhotoLibrary-\u0000\n\u202e"),
        ["nothing could be read"] = () => new PretendAnnouncement(),
        ["reading never ends"] = () => new PretendAnnouncement { Hangs = true },
        ["no id"] = () => With([PretendAnnouncement.Text("other", "1")]),
        ["no text"] = () => With([]),
        ["an id without a value"] = () => With([new KeyValuePair<string, byte[]?>("id", null)]),
        ["an id that is too short"] = () => PretendAnnouncement.At("192.168.1.33", id: PretendAnnouncement.GoodId[1..]),
        ["an id that is too long"] = () => PretendAnnouncement.At("192.168.1.33", id: PretendAnnouncement.GoodId + "1"),
        ["an id with odd characters"] = () => PretendAnnouncement.At("192.168.1.33", id: PretendAnnouncement.GoodId[..31] + "g"),
        ["two ids"] = () => With([PretendAnnouncement.Text("id", PretendAnnouncement.GoodId), PretendAnnouncement.Text("id", PretendAnnouncement.GoodId)]),
        ["too many text entries"] = () => With([.. Enumerable.Range(0, 4).Select(i => PretendAnnouncement.Text("a" + i, "")), PretendAnnouncement.Text("id", PretendAnnouncement.GoodId)]),
        ["too much text"] = () => With([PretendAnnouncement.Text("a", new string('x', 250)), PretendAnnouncement.Text("id", PretendAnnouncement.GoodId)]),
        ["port 0"] = () => PretendAnnouncement.At("192.168.1.33", port: 0),
        ["a negative port"] = () => PretendAnnouncement.At("192.168.1.33", port: -1),
        ["a port that is too big"] = () => PretendAnnouncement.At("192.168.1.33", port: 65536),
        ["no address"] = () => new PretendAnnouncement { Details = new AnnouncementDetails([], 5080, [PretendAnnouncement.Text("id", PretendAnnouncement.GoodId)]) },
    };

    [Theory]
    [MemberData(nameof(BrokenKinds))]
    public async Task BrokenAnnouncements_AreIgnored(string kind)
    {
        using var phone = await FinderTestApp.StartAsync();
        var computer = phone.AddComputer();

        await SearchOffAsync(phone, Broken[kind]());

        Assert.Empty(computer.Seen);
        await phone.AssertNothingChangedAsync();
        Assert.Contains("1 refused (1 broken)", Assert.Single(phone.Log));
    }

    [Fact]
    public async Task BrokenOnes_DoNotHideTheRealServer()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer();

        await SearchOffAsync(phone, [.. Broken.Values.Select(make => make()).Take(18), PretendAnnouncement.At("192.168.1.33")]);

        Assert.Equal("http://192.168.1.33:5080/", phone.Saved.Address.AbsoluteUri);
    }

    // ---------- Too many announcements ----------

    [Fact]
    public async Task Flood_StopsAtTheLimits_AndTheSearchEndsInTime()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.AddRange(Enumerable.Range(0, 5000).Select(i => PretendAnnouncement.At($"192.168.1.{100 + i % 100}")));
        foreach (var number in Enumerable.Range(100, 100))
        {
            // Every one of them takes the question and never answers.
            phone.AddComputer($"192.168.1.{number}:5080").Prove = async (_, stop) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, stop);
                return new HttpResponseMessage();
            };
        }

        await phone.Watch.CheckNowAsync(CancellationToken.None);
        var took = await phone.FinishSearchAsync();

        Assert.True(phone.Discovery.Given <= ServerFinder.MaxAnnouncements + 1, $"{phone.Discovery.Given} announcements were looked at");
        Assert.True(took <= ServerFinder.SearchLimit, $"the search took {took}");
        Assert.False(phone.Discovery.IsListening);
        await phone.AssertNothingChangedAsync();
    }

    [Fact]
    public async Task SlowAnnouncements_DoNotMakeTheSearchLonger()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.AddRange(Enumerable.Range(0, 20).Select(_ => new PretendAnnouncement { Hangs = true }));

        await phone.Watch.CheckNowAsync(CancellationToken.None);
        var took = await phone.FinishSearchAsync();

        Assert.True(took <= ServerFinder.ListenLimit + TimeSpan.FromSeconds(1), $"the search took {took}");
    }

    [Fact]
    public async Task OnlyFiveCandidates_AreAsked()
    {
        using var phone = await FinderTestApp.StartAsync();
        var fakes = Enumerable.Range(100, 12).Select(number => phone.AddComputer($"192.168.1.{number}:5080")).ToList();
        foreach (var fake in fakes)
        {
            fake.Prove = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        // Every address twice: the second time is no new candidate.
        await SearchOffAsync(phone, [.. Enumerable.Range(100, 6).Concat(Enumerable.Range(100, 12)).Select(number => PretendAnnouncement.At($"192.168.1.{number}"))]);

        Assert.Equal(ServerFinder.MaxCandidates, fakes.Sum(fake => fake.Seen.Count));
        Assert.All(fakes, fake => Assert.True(fake.Seen.Count <= 1));
        await phone.AssertNothingChangedAsync([.. fakes]);
    }

    // ---------- The key changed ----------

    [Fact]
    public async Task ChangedKey_NeverSwitches_AndShowsTheMessage()
    {
        using var phone = await FinderTestApp.StartAsync();
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var reinstalled = phone.AddComputer(key: newKey);
        Assert.False(phone.Keeper.ShowMessage);

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        Assert.True(phone.Keeper.ShowMessage);
        Assert.True(phone.Saved.KeyChanged);
        await phone.AssertNothingChangedAsync(reinstalled);

        // And it does not look again, however often the person asks.
        await phone.SearchAsync();
        await phone.PassAsync(TimeSpan.FromMinutes(3));
        Assert.Equal(1, phone.Discovery.Searches);
        Assert.Single(reinstalled.Seen);
    }

    [Fact]
    public async Task ChangedKeyMessage_IsShownOncePerAppStart()
    {
        using var phone = await FinderTestApp.StartAsync();
        await phone.App.Connection.SaveKeyStateAsync(phone.Saved, phone.Saved.PublicKey, keyChanged: true, CancellationToken.None);
        Assert.True(phone.Keeper.ShowMessage);

        phone.Keeper.MessageSeen();
        Assert.False(phone.Keeper.ShowMessage);

        // The next app start: the note was saved, so the box is there again.
        using var next = new ServerKeyKeeper(
            phone.App.Connection, phone.App.Trust, phone.App.Session, phone.Watch, phone.App.NewPageClient(), new PhotoLibrary.Mobile.Connect.EcdsaProofChecker());
        Assert.True(next.ShowMessage);
    }

    [Fact]
    public async Task AFakeWithAnotherKey_DoesNotStopTheRealServerFromBeingFound()
    {
        using var phone = await FinderTestApp.StartAsync();
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var fake = phone.AddComputer("192.168.1.66:5080", key: otherKey);
        phone.AddComputer();

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.66"), PretendAnnouncement.At("192.168.1.33"));

        Assert.Equal("http://192.168.1.33:5080/", phone.Saved.Address.AbsoluteUri);
        Assert.False(phone.Saved.KeyChanged);
        FinderTestApp.AssertOnlyProofQuestions(fake);
    }

    [Fact]
    public void ChangedKeyMessage_DoesNotShowTheFoundAddress()
    {
        Assert.DoesNotMatch(@"\d", ServerKeyTexts.Whole); // fixed words, no number at all
        Assert.StartsWith("Your server's security key has changed. The app did not connect to it by itself.", ServerKeyTexts.Whole);
        Assert.Equal("Type the address", ServerKeyTexts.TypeTheAddress);

        var box = File.ReadAllText(RepoFile("src", "PhotoLibrary.UI", "Components", "Status", "ServerKeyChangedBox.razor"));
        Assert.DoesNotContain("ServerConnection", box); // the box does not even know an address
        Assert.DoesNotContain("Authority", box);
    }

    [Fact]
    public async Task ChangedKey_AtTheSavedAddress_IsNotSavedSilently()
    {
        using var phone = await FinderTestApp.StartAsync();
        var oldKey = phone.Saved.PublicKey;
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        phone.Server.PublicKey = newKey.ExportSubjectPublicKeyInfo();

        // The next app start asks for the key again.
        using var next = new ServerKeyKeeper(
            phone.App.Connection, phone.App.Trust, phone.App.Session, phone.Watch, phone.App.NewPageClient(), new PhotoLibrary.Mobile.Connect.EcdsaProofChecker());
        await phone.App.Trust.CheckNowAsync(CancellationToken.None);
        await next.LastQuestion;

        Assert.Equal(oldKey, phone.Saved.PublicKey);
        Assert.True(phone.Saved.KeyChanged);
        Assert.True(next.ShowMessage);

        // The server gives the old key again: the note goes away (only a stranger had another key).
        phone.Server.PublicKey = Convert.FromBase64String(oldKey!);
        using var later = new ServerKeyKeeper(
            phone.App.Connection, phone.App.Trust, phone.App.Session, phone.Watch, phone.App.NewPageClient(), new PhotoLibrary.Mobile.Connect.EcdsaProofChecker());
        await phone.App.Trust.CheckNowAsync(CancellationToken.None);
        await later.LastQuestion;
        Assert.False(phone.Saved.KeyChanged);
    }

    [Fact]
    public async Task TypedAddress_AfterAChangedKey_KeepsTheLogin_AndSavesTheNewKey()
    {
        using var phone = await FinderTestApp.StartAsync();
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        phone.AddComputer(key: newKey);
        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));
        Assert.True(phone.Keeper.ShowMessage);

        // The member types the address: from now on the server there is the one the person chose.
        phone.Server.Computers.Clear();
        phone.Server.PublicKey = newKey.ExportSubjectPublicKeyInfo();
        var found = await phone.App.Connector.ConnectAsync(FinderTestApp.NewHost, CancellationToken.None);
        var outcome = await phone.App.Switcher.ChooseAsync(found, CancellationToken.None);
        await phone.Watch.CheckNowAsync(CancellationToken.None);
        await phone.Keeper.LastQuestion;

        Assert.Equal(ChooseOutcome.SameServerNewAddress, outcome);
        Assert.True(await phone.App.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal("http://192.168.1.33:5080/", phone.Saved.Address.AbsoluteUri);
        Assert.Equal(Convert.ToBase64String(newKey.ExportSubjectPublicKeyInfo()), phone.Saved.PublicKey);
        Assert.False(phone.Saved.KeyChanged);
        Assert.False(phone.Keeper.ShowMessage);
    }

    // ---------- Nothing private before the proof ----------

    [Fact]
    public async Task NothingButTheProofQuestion_IsSentBeforeTheProof()
    {
        using var phone = await FinderTestApp.StartAsync();
        var server = phone.AddComputer();
        string[]? atTheProof = null;
        server.Prove = (random, _) =>
        {
            atTheProof = [.. server.Seen.Select(request => request.Line)];
            return Task.FromResult(server.Signed(random));
        };
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));

        await phone.SearchAsync();

        Assert.Equal(["POST /api/v1/server/prove"], atTheProof!); // the very first request
        Assert.False(server.Seen[0].HasLogin);
        Assert.Equal("", server.Seen[0].Headers);
        Assert.Equal(["POST /api/v1/server/prove", "GET /api/v1/server/info"], server.Seen.Take(2).Select(request => request.Line));
        Assert.All(server.Seen, request => Assert.False(request.HasLogin));
    }

    [Fact]
    public async Task Redirect_IsNotFollowed()
    {
        using var phone = await FinderTestApp.StartAsync();
        var target = phone.AddComputer("192.168.1.77:5080");
        var fake = phone.AddComputer();
        fake.Prove = (_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            redirect.Headers.Location = new Uri("http://192.168.1.77:5080/api/v1/server/prove");
            return Task.FromResult(redirect);
        };

        await SearchOffAsync(phone, PretendAnnouncement.At("192.168.1.33"));

        Assert.Empty(target.Seen);
        await phone.AssertNothingChangedAsync(fake);
    }

    [Fact]
    public async Task ARequestOnItsWay_WhenTheAddressChanges_IsNotSentToTheOldAddress()
    {
        // The address handler already wrote the old address into the request; then the finder saves the new one. The "it is my server" answer is about
        // the new address, so the request (it carries the login) must not go to the old one, where another computer may be now.
        using var phone = await FinderTestApp.StartAsync();
        phone.App.Trust.Reset();
        var gate = new TaskCompletionSource();
        var info = phone.Server.InfoAnswer;
        phone.Server.InfoAnswer = async _ =>
        {
            await gate.Task;
            phone.Server.InfoAnswer = info;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        };
        var request = phone.App.NewPageClient().GetAsync("api/v1/test");
        await Task.Delay(50);

        Assert.True(await phone.App.Connection.MoveAsync(phone.Saved, new Uri("http://192.168.1.33:5080/"), CancellationToken.None));
        gate.SetResult();

        await Assert.ThrowsAsync<HttpRequestException>(() => request);
        Assert.DoesNotContain(phone.Server.Uris, uri => uri.AbsolutePath == "/api/v1/test");
    }

    // ---------- The log ----------

    [Fact]
    public async Task RefusedCandidates_AreLogged_WithoutPersonalData()
    {
        using var phone = await FinderTestApp.StartAsync();
        phone.AddComputer().Prove = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        await SearchOffAsync(
            phone,
            PretendAnnouncement.At("10.9.8.7"),
            PretendAnnouncement.At("8.8.8.8"),
            PretendAnnouncement.At("192.168.1.33", name: "PhotoLibrary-Smith family"));

        Assert.Equal("Server search: not found, 3 refused (2 wrong network, 1 no proof)", Assert.Single(phone.Log));
    }

    private static async Task AssertNeverAskedAsync(string address, WifiNetwork? wifi = null)
    {
        using var phone = await FinderTestApp.StartAsync();
        var host = new IPEndPoint(IPAddress.Parse(address), 5080).ToString();
        var computer = phone.AddComputer(host); // it could even prove itself, but it is not asked
        phone.Wifi.Now = wifi ?? phone.Wifi.Now;

        await SearchOffAsync(phone, PretendAnnouncement.At(address));

        Assert.Empty(computer.Seen);
        await phone.AssertNothingChangedAsync();
        Assert.Contains("1 wrong network", Assert.Single(phone.Log));
    }

    private static PretendAnnouncement With(IReadOnlyList<KeyValuePair<string, byte[]?>> text) =>
        new() { Details = new AnnouncementDetails([IPAddress.Parse("192.168.1.33")], 5080, text) };

    private static async Task SearchOffAsync(FinderTestApp phone, params IFoundAnnouncement[] announcements)
    {
        phone.HomeServerIsOff();
        phone.Discovery.Announcements.AddRange(announcements);
        await phone.SearchAsync();
        Assert.Equal(1, phone.Discovery.Searches);
    }

    private static string RepoFile(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "PhotoLibrary.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine([folder.FullName, .. parts]);
    }
}
