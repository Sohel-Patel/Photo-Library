using System.Net;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.UI.Pairing;

namespace PhotoLibrary.UI.Tests.Pairing;

public sealed class PairingPageStateTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
    private readonly PairingStub _server;
    private readonly PairingPageState _state;

    public PairingPageStateTests()
    {
        _server = new PairingStub(_clock);
        _state = new PairingPageState(new PairingClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") }), _clock);
    }

    private static readonly CancellationToken Never = CancellationToken.None;

    /// <summary>One second passes and the page ticks, like its timer does.</summary>
    private async Task TickSecondsAsync(int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await _state.TickAsync(Never);
        }
    }

    [Fact]
    public void BeforeTheClick_NoCodeIsMade()
    {
        Assert.Equal(PairingStage.NotStarted, _state.Stage);
        Assert.Null(_state.Link);
        Assert.Empty(_server.Log);
    }

    [Fact]
    public async Task ShowCode_MakesACodeAndWaitsForThePhone()
    {
        await _state.ShowCodeAsync(Never);

        Assert.Equal(PairingStage.Waiting, _state.Stage);
        Assert.Equal(PairingStub.SecretLink, _state.Link);
        Assert.Equal(["http://192.168.1.20:5080"], _state.Addresses);
        Assert.Equal(1, _server.CodesMade);
    }

    [Fact]
    public async Task Countdown_ShowsTheMinutesLeft()
    {
        await _state.ShowCodeAsync(Never);
        Assert.Equal("10:00", _state.TimeLeftText);

        await TickSecondsAsync(79);

        Assert.Equal("8:41", _state.TimeLeftText);
        Assert.Equal(521, _state.SecondsLeft);
    }

    [Fact]
    public async Task WhileWaiting_TheServerIsAskedEveryTwoSeconds_NotEverySecond()
    {
        await _state.ShowCodeAsync(Never);

        await TickSecondsAsync(1);
        Assert.Equal(0, _server.StatusCalls);

        await TickSecondsAsync(1);
        Assert.Equal(1, _server.StatusCalls);

        await TickSecondsAsync(4);
        Assert.Equal(3, _server.StatusCalls);
    }

    [Fact]
    public async Task WhenAPhoneUsesTheCode_ThePageShowsItsName()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Used;

        await TickSecondsAsync(2);

        Assert.Equal(PairingStage.Connected, _state.Stage);
        Assert.Equal("Galaxy S21 FE", _state.DeviceName);
        Assert.Null(_state.Link); // a used code is not kept
    }

    [Fact]
    public async Task APhoneWithoutAName_IsCalledAPhone()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Used;
        _server.DeviceName = "  ";

        await TickSecondsAsync(2);

        Assert.Equal("A phone", _state.DeviceName);
    }

    [Fact]
    public async Task WhenTheTimeIsOver_TheCodeIsExpired()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Expired;

        await TickSecondsAsync(2);

        Assert.Equal(PairingStage.Expired, _state.Stage);
        Assert.Null(_state.Link);
    }

    [Fact]
    public async Task ACodeCancelledSomewhereElse_IsShownAsReplaced()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Cancelled;

        await TickSecondsAsync(2);

        Assert.Equal(PairingStage.Replaced, _state.Stage);
    }

    [Fact]
    public async Task AfterTheTimeIsOver_TheCountdownStaysAtZero_UntilTheServerAnswers()
    {
        await _state.ShowCodeAsync(Never);

        _clock.Advance(TimeSpan.FromMinutes(11));

        Assert.Equal("0:00", _state.TimeLeftText);
        Assert.Equal(PairingStage.Waiting, _state.Stage); // only the server decides: the last second could have been a scan
    }

    [Fact]
    public async Task MakeANewCode_ReplacesTheOldOne()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Expired;
        await TickSecondsAsync(2);

        await _state.ShowCodeAsync(Never);

        Assert.Equal(PairingStage.Waiting, _state.Stage);
        Assert.Equal(2, _server.CodesMade);
        Assert.NotNull(_state.Link);
    }

    [Fact]
    public async Task NoAddressForAPhone_ShowsTheServersReason_AndNoCode()
    {
        _server.CreateFails = (HttpStatusCode.Conflict, "This server answers on this computer only.");

        await _state.ShowCodeAsync(Never);

        Assert.Equal(PairingStage.Problem, _state.Stage);
        Assert.Equal("This server answers on this computer only.", _state.Message);
        Assert.Null(_state.Link);
    }

    [Fact]
    public async Task ServerOff_WhenMakingACode_ShowsAClearMessage()
    {
        _server.IsDown = true;

        await _state.ShowCodeAsync(Never);

        Assert.Equal(PairingStage.Problem, _state.Stage);
        Assert.False(string.IsNullOrWhiteSpace(_state.Message));
    }

    [Fact]
    public async Task ServerOffForAMoment_WhileWaiting_KeepsTheCodeAndTriesAgain()
    {
        await _state.ShowCodeAsync(Never);
        _server.IsDown = true;
        await TickSecondsAsync(2);

        Assert.Equal(PairingStage.Waiting, _state.Stage);
        Assert.NotNull(_state.Message);

        _server.IsDown = false;
        await TickSecondsAsync(2);

        Assert.Null(_state.Message);
    }

    [Fact]
    public async Task ThatWasNotMe_LogsThePhoneOut()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Used;
        await TickSecondsAsync(2);

        await _state.NotMeAsync(Never);

        Assert.True(_state.PhoneLoggedOut);
        Assert.Contains($"DELETE /api/v1/devices/{PairingStub.PhoneId:D}", _server.Log);
    }

    [Fact]
    public async Task ThatWasNotMe_WhenItFails_SaysSoAndCanBeTriedAgain()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Used;
        await TickSecondsAsync(2);
        _server.LogOutDeviceStatus = HttpStatusCode.InternalServerError;

        await _state.NotMeAsync(Never);

        Assert.False(_state.PhoneLoggedOut);
        Assert.NotNull(_state.Message);

        _server.LogOutDeviceStatus = HttpStatusCode.NoContent;
        await _state.NotMeAsync(Never);

        Assert.True(_state.PhoneLoggedOut);
    }

    [Fact]
    public async Task ThatWasNotMe_BeforeAPhoneConnected_DoesNothing()
    {
        await _state.ShowCodeAsync(Never);

        await _state.NotMeAsync(Never);

        Assert.DoesNotContain(_server.Log, line => line.Contains($"/devices/{PairingStub.PhoneId:D}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LeavingThePage_CancelsACodeNobodyUsed()
    {
        await _state.ShowCodeAsync(Never);

        await _state.LeaveAsync();

        Assert.Contains($"DELETE /api/v1/devices/pairing-codes/{PairingStub.CodeId:D}", _server.Log);
        Assert.Equal(PairingStage.NotStarted, _state.Stage);
        Assert.Null(_state.Link);
    }

    [Fact]
    public async Task LeavingThePage_AfterAPhoneConnected_CancelsNothing()
    {
        await _state.ShowCodeAsync(Never);
        _server.State = PairingCodeStates.Used;
        await TickSecondsAsync(2);

        await _state.LeaveAsync();

        Assert.DoesNotContain(_server.Log, line => line.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Equal(PairingStage.NotStarted, _state.Stage); // the next visit starts clean
    }

    [Fact]
    public async Task LeavingThePage_WhenTheServerIsOff_DoesNotThrow()
    {
        await _state.ShowCodeAsync(Never);
        _server.IsDown = true;

        await _state.LeaveAsync();

        Assert.Equal(PairingStage.NotStarted, _state.Stage);
    }
}
