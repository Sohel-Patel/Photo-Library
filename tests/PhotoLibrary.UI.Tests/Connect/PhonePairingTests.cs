using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// The flow after a QR code was scanned, against the pretend server. The main rule: the code never goes to a server whose id
/// is not the one in the QR code, and never to an address that breaks the home-network rule.
/// </summary>
public sealed class PhonePairingTests : IDisposable
{
    private const string PairRequest = "POST /api/v1/devices/pair";
    private const string Phone = "Galaxy S21 FE";

    private readonly ConnectTestApp _app = new();

    public PhonePairingTests() => _app.ExpectPairingCode();

    public void Dispose() => _app.Dispose();

    private Task<PairingResult> ScanAsync(string? text, bool confirmed = false) =>
        _app.Pairing.PairAsync(text, Phone, confirmed, CancellationToken.None);

    private bool CodeWasSent => _app.Server.Log.Contains(PairRequest);

    // ----- The good way -----

    [Fact]
    public async Task AGoodCode_LogsThePhoneInAndSavesTheServer()
    {
        var result = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal(FakeServer.UserName, result.UserName);
        Assert.NotNull(_app.TokenStore.Tokens);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(ConnectTestApp.HomeAddress, _app.Connection.Address?.AbsoluteUri);
        Assert.Equal(FakeServer.DefaultServerId, _app.ServerStore.Saved?.ServerId);
        Assert.Equal([Phone], _app.Server.PairedDeviceNames);
    }

    [Fact]
    public async Task TheCode_IsSentOnlyAfterTheServerSaidItsId()
    {
        await ScanAsync(ConnectTestApp.QrText());

        var log = _app.Server.Log;
        Assert.True(log.IndexOf("GET /api/v1/server/info") < log.IndexOf(PairRequest), string.Join(" | ", log));
    }

    [Fact]
    public async Task AfterAGoodCode_TheLoginEventIsRaisedAndTheAccessTokenWorks()
    {
        var raised = 0;
        _app.Session.LoginStateChanged += () => raised++;

        await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(1, raised);
        Assert.NotNull(await _app.Session.GetAccessTokenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TheSecondAddress_IsUsedWhenTheFirstOneIsDead()
    {
        _app.Server.UnreachableHosts.Add("192.168.1.20:5080");

        var result = await ScanAsync(ConnectTestApp.QrText("http://192.168.1.20:5080", null, ConnectTestApp.Code, "http://192.168.1.77:5080"));

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal("http://192.168.1.77:5080/", _app.Connection.Address?.AbsoluteUri);
        Assert.All(_app.Server.Uris, uri => Assert.Equal("192.168.1.77:5080", uri.Authority));
    }

    [Fact]
    public async Task OnlyAServerWithTheRightId_GetsTheCode()
    {
        // The first address is a different computer (another id). The second one is ours.
        _app.Server.ServerIdByHost["192.168.1.20:5080"] = ConnectTestApp.OtherServerId;

        var result = await ScanAsync(ConnectTestApp.QrText("http://192.168.1.20:5080", null, ConnectTestApp.Code, "http://192.168.1.77:5080"));

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        var pairRequests = _app.Server.Uris.Where(uri => uri.AbsolutePath == "/api/v1/devices/pair").ToList();
        Assert.Equal("192.168.1.77:5080", Assert.Single(pairRequests).Authority);
    }

    [Fact]
    public async Task TheDeviceName_IsCleanedAndCut()
    {
        await _app.Pairing.PairAsync(ConnectTestApp.QrText(), "  " + new string('x', 150) + "\n", false, CancellationToken.None);

        Assert.Equal(DeviceNames.MaxLength, Assert.Single(_app.Server.PairedDeviceNames).Length);
    }

    // ----- Nothing is sent -----

    [Fact]
    public async Task ADifferentServerId_GetsNothing_AndNothingIsSaved()
    {
        var result = await ScanAsync(ConnectTestApp.QrText(id: ConnectTestApp.OtherServerId));

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(PairingTexts.OtherServer, result.Message);
        Assert.False(CodeWasSent);
        NothingSaved();
    }

    [Fact]
    public async Task APublicHttpAddress_GetsNothing_NotEvenTheQuestion()
    {
        var result = await ScanAsync(ConnectTestApp.QrText("http://8.8.8.8:5080"));

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(HomeNetwork.PlainHttpMessage, result.Message);
        Assert.Empty(_app.Server.Log); // no request reached any server
        NothingSaved();
    }

    [Fact]
    public async Task APublicHttpNameWithNoHomeAddress_GetsNothing()
    {
        _app.Resolver.Names["photos.example.com"] = [System.Net.IPAddress.Parse("93.184.216.34")];

        var result = await ScanAsync(ConnectTestApp.QrText("http://photos.example.com:5080"));

        Assert.Equal(HomeNetwork.PlainHttpMessage, result.Message);
        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task APublicHttpAddressNextToAHomeOne_IsSkipped_AndTheHomeOneIsUsed()
    {
        var result = await ScanAsync(ConnectTestApp.QrText("http://8.8.8.8:5080", null, ConnectTestApp.Code, "http://192.168.1.20:5080"));

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.All(_app.Server.Uris, uri => Assert.Equal("192.168.1.20:5080", uri.Authority));
    }

    [Fact]
    public async Task AnAddressThatCannotBeFound_GetsNothing()
    {
        var result = await ScanAsync(ConnectTestApp.QrText("http://no-such-name.home:5080"));

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Contains("no-such-name.home", result.Message);
        Assert.Empty(_app.Server.Log);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("hello")]
    [InlineData("https://www.example.com/")]
    public async Task NotAPairingCode_SendsNothing(string? text)
    {
        var result = await ScanAsync(text);

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(PairingTexts.NotAPairingCode, result.Message);
        Assert.Empty(_app.Server.Log);
        NothingSaved();
    }

    [Fact]
    public async Task WhenNobodyAnswers_TheMessageSaysSo_AndNothingIsSaved()
    {
        _app.Server.IsDown = true;

        var result = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Contains("Cannot reach", result.Message);
        NothingSaved();
    }

    [Fact]
    public async Task APairRequestToAPublicHttpAddress_IsStoppedByTheGuardedChainToo()
    {
        // The chain is a second wall: even if the saved address were wrong, the code would not leave the phone.
        await _app.Connection.SaveAsync(new SavedServer(new Uri("http://8.8.8.8:5080/"), FakeServer.DefaultServerId, "x"), CancellationToken.None);

        var result = await _app.Session.PairAsync(ConnectTestApp.Code, Phone, CancellationToken.None);

        Assert.Equal(PairProblem.CannotReach, result.Problem);
        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task APairRequestToAnotherServerAtTheSavedAddress_IsStoppedByTheGuardedChainToo()
    {
        await _app.SaveServerAsync(); // saved: the default id
        _app.Server.ServerId = ConnectTestApp.OtherServerId; // but now another server answers there

        var result = await _app.Session.PairAsync(ConnectTestApp.Code, Phone, CancellationToken.None);

        Assert.Equal(PairProblem.DifferentServer, result.Problem);
        Assert.False(CodeWasSent);
        Assert.Null(_app.TokenStore.Tokens);
    }

    // ----- The server says no -----

    [Fact]
    public async Task TooManyTries_IsACalmMessage_NotABadCode()
    {
        _app.Server.TooManyPairTries = true;

        var result = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome); // not Login: the code is probably fine
        Assert.Equal(PairingTexts.TooManyTries, result.Message);
        Assert.DoesNotContain("not valid", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("used", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("minute", result.Message);
        Assert.Null(_app.TokenStore.Tokens);
    }

    [Fact]
    public async Task AfterTooManyTries_TheSameCodeStillWorksLater()
    {
        _app.Server.TooManyPairTries = true;
        await ScanAsync(ConnectTestApp.QrText());
        _app.Server.TooManyPairTries = false;

        var result = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
    }

    [Theory]
    [InlineData("This code was already used.")]
    [InlineData("This code has expired.")]
    [InlineData("This code is not valid.")]
    public async Task ARefusedCode_GoesToLoginWithTheServersWords_AndSavesNoTokens(string serverWords)
    {
        var code = ConnectTestApp.Code;
        switch (serverWords)
        {
            case "This code was already used.":
                _app.Server.UsedPairingCodes.Add(code);
                break;
            case "This code has expired.":
                _app.Server.ExpiredPairingCodes.Add(code);
                break;
            default:
                _app.Server.ValidPairingCode = "SomethingElseSomethingE";
                break;
        }

        var result = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.GoToLogin, result.Outcome);
        Assert.Equal(serverWords, result.Message);
        Assert.Null(_app.TokenStore.Tokens);
        Assert.Equal(FakeServer.DefaultServerId, _app.ServerStore.Saved?.ServerId); // the server is known: the password can be typed
    }

    [Fact]
    public async Task TheSameCodeTwice_IsRefusedTheSecondTime()
    {
        await ScanAsync(ConnectTestApp.QrText());
        await _app.Session.LogoutAsync(CancellationToken.None);

        var second = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.GoToLogin, second.Outcome);
        Assert.Equal("This code was already used.", second.Message);
        Assert.Null(_app.TokenStore.Tokens);
    }

    [Fact]
    public async Task TheCode_IsNeverInAMessageOrAResult()
    {
        _app.Server.TooManyPairTries = true;
        var tooMany = await ScanAsync(ConnectTestApp.QrText());
        _app.Server.TooManyPairTries = false;
        var wrongServer = await ScanAsync(ConnectTestApp.QrText(id: ConnectTestApp.OtherServerId));
        var good = await ScanAsync(ConnectTestApp.QrText());
        var used = await ScanAsync(ConnectTestApp.QrText());

        foreach (var result in new[] { tooMany, wrongServer, good, used })
        {
            Assert.DoesNotContain(ConnectTestApp.Code, result.ToString(), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(ConnectTestApp.Code, _app.ServerStore.Saved?.ToString() ?? "", StringComparison.Ordinal);
    }

    // ----- Already logged in -----

    [Fact]
    public async Task LoggedInToTheSameServer_AsksFirst_AndChangesNothing()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var tokensBefore = _app.TokenStore.Tokens;
        var logCount = _app.Server.Log.Count;

        var result = await ScanAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.NeedsConfirmation, result.Outcome);
        Assert.Equal(PairingQuestion.SameServer, result.Question);
        Assert.Equal(PairingTexts.SameServerQuestion, result.Message);
        Assert.Same(tokensBefore, _app.TokenStore.Tokens);
        Assert.Equal(0, _app.Server.LogoutCalls);
        Assert.False(CodeWasSent);
        Assert.DoesNotContain(_app.Server.Log.Skip(logCount), line => line.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoggedInToTheSameServer_ConfirmedPairsFirst_ThenLogsTheOldDeviceOut()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var oldAccessToken = _app.TokenStore.Tokens!.AccessToken;

        var result = await ScanAsync(ConnectTestApp.QrText(), confirmed: true);

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        var newAccessToken = _app.TokenStore.Tokens!.AccessToken;
        Assert.NotEqual(oldAccessToken, newAccessToken);
        Assert.Equal([Phone], _app.Server.PairedDeviceNames);
        Assert.Equal([oldAccessToken], _app.Server.LoggedOutAccessTokens); // only the OLD device was logged out
        var log = _app.Server.Log;
        Assert.True(log.IndexOf(PairRequest) < log.FindIndex(line => line.StartsWith("POST /api/v1/auth/logout", StringComparison.Ordinal)),
            "the old device must be logged out AFTER the pairing: " + string.Join(" | ", log));
        Assert.Equal(newAccessToken, await _app.Session.GetAccessTokenAsync(CancellationToken.None)); // the new login works
    }

    [Fact]
    public async Task LoggedInToTheSameServer_WhenTheOldAccessTokenIsGone_StillPairs()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var oldAccessToken = _app.TokenStore.Tokens!.AccessToken;
        _app.Clock.Advance(TimeSpan.FromMinutes(20)); // the old access token has ended: the server refuses its logout

        var result = await ScanAsync(ConnectTestApp.QrText(), confirmed: true);

        Assert.Equal(PairingOutcome.Paired, result.Outcome); // the failed old logout changes nothing for the person
        Assert.NotEqual(oldAccessToken, _app.TokenStore.Tokens!.AccessToken);
    }

    [Theory]
    [InlineData("used")]
    [InlineData("expired")]
    [InlineData("not valid")]
    [InlineData("too many tries")]
    public async Task LoggedInToTheSameServer_WhenThePairingFails_TheOldLoginStaysExactlyAsItWas(string failure)
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var oldTokens = _app.TokenStore.Tokens;
        var oldServer = _app.ServerStore.Saved;
        switch (failure)
        {
            case "used": _app.Server.UsedPairingCodes.Add(ConnectTestApp.Code); break;
            case "expired": _app.Server.ExpiredPairingCodes.Add(ConnectTestApp.Code); break;
            case "not valid": _app.Server.ValidPairingCode = "SomethingElseSomethingE"; break;
            case "too many tries": _app.Server.TooManyPairTries = true; break;
        }

        // The QR code names the same server at a NEW address, so a wrong "address back" would show.
        var result = await ScanAsync(ConnectTestApp.QrText("http://192.168.1.77:5080"), confirmed: true);

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome); // still logged in: stay and say why, not Login
        Assert.NotNull(result.Message);
        Assert.Same(oldTokens, _app.TokenStore.Tokens); // the very same tokens
        Assert.Equal(0, _app.Server.LogoutCalls); // nobody was logged out
        Assert.Empty(_app.Server.PairedDeviceNames);
        Assert.Equal(oldServer, _app.ServerStore.Saved); // the saved server is as it was, address too
        Assert.Equal(oldServer?.Address, _app.Connection.Address);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(oldTokens!.AccessToken, await _app.Session.GetAccessTokenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LoggedInToTheSameServer_WhenThePairRequestCannotBeSent_TheOldLoginStays()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var oldTokens = _app.TokenStore.Tokens;
        _app.Server.ServerId = ConnectTestApp.OtherServerId; // another server answers at the saved address
        _app.Trust.Reset(); // (a network change or the app coming back: the old "yes" is forgotten)

        var result = await _app.Session.PairAsync(ConnectTestApp.Code, Phone, endOldLogin: true, CancellationToken.None);

        Assert.Equal(PairProblem.DifferentServer, result.Problem);
        Assert.Same(oldTokens, _app.TokenStore.Tokens);
        Assert.Equal(0, _app.Server.LogoutCalls);
    }

    [Fact]
    public async Task LoggedInToAnotherServer_AsksFirst_AndChangesNothing()
    {
        await _app.SaveServerAsync(); // logged in to the default server at .20
        await _app.LoginAsync();
        _app.Server.ServerIdByHost["192.168.1.77:5080"] = ConnectTestApp.OtherServerId; // the QR code's server is at .77

        var result = await ScanAsync(ConnectTestApp.QrText("http://192.168.1.77:5080", ConnectTestApp.OtherServerId));

        Assert.Equal(PairingOutcome.NeedsConfirmation, result.Outcome);
        Assert.Equal(PairingQuestion.OtherServer, result.Question);
        Assert.Equal("Home PC", result.ServerName);
        Assert.Equal(FakeServer.DefaultServerId, _app.ServerStore.Saved?.ServerId); // still the old server
        Assert.NotNull(_app.TokenStore.Tokens);
        Assert.Equal(0, _app.Server.LogoutCalls);
        Assert.False(CodeWasSent);
    }

    [Fact]
    public async Task LoggedInToAnotherServer_ConfirmedSwitchesAndPairs()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.ServerIdByHost["192.168.1.77:5080"] = ConnectTestApp.OtherServerId;

        var result = await ScanAsync(ConnectTestApp.QrText("http://192.168.1.77:5080", ConnectTestApp.OtherServerId), confirmed: true);

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal(1, _app.Server.LogoutCalls); // the old server was told (it still answered as itself)
        Assert.Equal(ConnectTestApp.OtherServerId, _app.ServerStore.Saved?.ServerId);
        Assert.Equal("http://192.168.1.77:5080/", _app.Connection.Address?.AbsoluteUri);
        Assert.NotNull(_app.TokenStore.Tokens);
    }

    [Fact]
    public async Task NotLoggedIn_ButTheSameServerAtANewAddress_SavesTheNewAddressAndPairs()
    {
        await _app.SaveServerAsync(); // known server, no login

        var result = await ScanAsync(ConnectTestApp.QrText("http://192.168.1.77:5080"));

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal("http://192.168.1.77:5080/", _app.Connection.Address?.AbsoluteUri);
        Assert.Equal(0, _app.Server.LogoutCalls);
    }

    [Fact]
    public async Task ConfirmedAnswer_WhenNobodyIsLoggedInAnyMore_JustPairs()
    {
        var result = await ScanAsync(ConnectTestApp.QrText(), confirmed: true);

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal(0, _app.Server.LogoutCalls);
    }

    private void NothingSaved()
    {
        Assert.Null(_app.Connection.Current);
        Assert.Null(_app.ServerStore.Saved);
        Assert.Null(_app.TokenStore.Tokens);
    }
}
