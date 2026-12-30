using System.Net;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.UI.Admin;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>Task 5.4g: "Phone connections" on the Users page, and the security warnings on the Users and Report pages.</summary>
public sealed class PhoneConnectionsStateTests
{
    private static readonly CancellationToken Never = CancellationToken.None;
    private readonly AdminStub _server = new();
    private readonly AdminClient _client;
    private readonly PhoneConnectionsState _state;

    public PhoneConnectionsStateTests()
    {
        _client = new AdminClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") });
        _state = new PhoneConnectionsState(_client);
    }

    [Fact]
    public async Task UsersPage_NamesPhonesThatAreNotEncrypted()
    {
        await _state.LoadAsync(Never);

        Assert.Equal("Ben", Assert.Single(_state.NotEncrypted).UserName);
        Assert.Equal("Not encrypted: update the app", PhoneConnectionTexts.Status(_state.NotEncrypted[0]));
        Assert.Contains("1 phone is not encrypted yet", PhoneConnectionTexts.TurnOnMessage(_state.NotEncrypted, 5090), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheQuestionNamesThePhonesAsTheyAreNow_AndChangesNothingYet()
    {
        await _state.LoadAsync(Never);
        _server.Encryption = _server.Encryption with
        {
            Phones = [.. _server.Encryption.Phones, new PhoneConnection("Anna", "Old tablet", false, null)],
        };

        await _state.AskAsync(Never);

        Assert.True(_state.IsAsking);
        Assert.Equal(2, _state.NotEncrypted.Count); // the tablet was not there when the page opened
        Assert.False(_server.Encryption.OnlyEncrypted);
    }

    [Fact]
    public async Task OnlyConfirmTurnsItOn_AndItCanBeTurnedOffAgain()
    {
        await _state.LoadAsync(Never);
        await _state.AskAsync(Never);
        _state.Cancel();
        await _state.ConfirmAsync(Never); // no question is open any more
        Assert.False(_server.Encryption.OnlyEncrypted);

        await _state.AskAsync(Never);
        await _state.ConfirmAsync(Never);
        Assert.True(_state.Current!.OnlyEncrypted);

        await _state.AskAsync(Never);
        await _state.ConfirmAsync(Never);
        Assert.False(_state.Current!.OnlyEncrypted);
    }

    [Fact]
    public async Task WhileHttpsIsNotRunning_ItCannotBeTurnedOn_ButStillBeTurnedOff()
    {
        _server.Encryption = _server.Encryption with { IsRunning = false };
        await _state.LoadAsync(Never);
        Assert.False(_state.CanChange);

        _server.Encryption = _server.Encryption with { OnlyEncrypted = true };
        await _state.LoadAsync(Never);
        Assert.True(_state.CanChange);
    }

    [Fact]
    public async Task ARefusalOfTheServer_IsShownInItsWords()
    {
        await _state.LoadAsync(Never);
        await _state.AskAsync(Never);
        _server.Fail = (HttpStatusCode.Conflict, "Turn this on in the web page on the server PC.");

        await _state.ConfirmAsync(Never);

        Assert.Equal("Turn this on in the web page on the server PC.", _state.Error);
        Assert.False(_state.Current!.OnlyEncrypted);
    }

    [Fact]
    public async Task Report_WarnsWhenHttpsIsOff()
    {
        _server.Warnings = ["Encrypted connections are off: port 5443 is used by another program."];
        var warnings = new SecurityWarningsState(_client);

        await warnings.LoadAsync(Never);

        Assert.Equal(_server.Warnings, warnings.Warnings);
        Assert.Null(warnings.NewKeyWarning); // no button: this one goes away when its cause is gone
    }

    [Fact]
    public async Task OnlyTheNewKeyWarningCanBeClosed_TheOthersStay()
    {
        _server.Warnings = ["Encrypted connections are off.", "This server has a new security key."];
        _server.NewKeyWarning = "This server has a new security key.";
        var warnings = new SecurityWarningsState(_client);
        await warnings.LoadAsync(Never);

        await warnings.CloseNewKeyWarningAsync(Never);

        Assert.Equal(["Encrypted connections are off."], warnings.Warnings);
        Assert.Contains("connect every phone again", SecurityWarningsState.CloseText, StringComparison.Ordinal);
    }
}
