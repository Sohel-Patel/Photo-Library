using System.Net;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.UI.Admin;

namespace PhotoLibrary.UI.Tests.Admin;

public sealed class InvitesPageStateTests
{
    private static readonly CancellationToken Never = CancellationToken.None;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly InviteStub _server;
    private readonly InvitesPageState _state;

    public InvitesPageStateTests()
    {
        _server = new InviteStub(_clock);
        _state = new InvitesPageState(new AdminClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") }), _clock);
    }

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
    public async Task OpeningThePage_ReadsTheList_ButMakesNoInvite()
    {
        await _state.LoadAsync(Never);

        Assert.Equal(InviteStage.NotStarted, _state.Stage);
        Assert.Null(_state.Link);
        Assert.Equal(0, _server.InvitesMade);
        Assert.DoesNotContain(_server.Log, line => line.StartsWith("POST", StringComparison.Ordinal));
        Assert.False(_state.Loading);
    }

    [Fact]
    public async Task Make_MakesAnInviteWithTheLabel_AndShowsIt()
    {
        _state.Label = "  Mum ";

        await _state.MakeAsync(Never);

        Assert.Equal(InviteStage.Waiting, _state.Stage);
        Assert.Equal(InviteStub.LinkOf(1), _state.Link);
        Assert.Equal(["http://192.168.1.20:5080"], _state.Addresses);
        Assert.Equal("Mum", _state.ShownLabel);
        Assert.Contains("\"label\":\"Mum\"", _server.LastBody, StringComparison.Ordinal);
        Assert.Equal("", _state.Label); // the box is empty for the next invite
        Assert.Single(_state.Invites); // the new invite is in the list at once
    }

    [Fact]
    public async Task Make_WithNoLabel_SendsNoLabel()
    {
        _state.Label = "   ";

        await _state.MakeAsync(Never);

        Assert.Contains("\"label\":null", _server.LastBody, StringComparison.Ordinal);
        Assert.Null(_state.ShownLabel);
    }

    [Fact]
    public async Task TimeLeft_CountsDown()
    {
        await _state.MakeAsync(Never);
        Assert.Equal("60:00", _state.TimeLeftText);

        _clock.Advance(TimeSpan.FromSeconds(75));

        Assert.Equal("58:45", _state.TimeLeftText);
    }

    [Fact]
    public async Task WhenAPhoneUsesTheInvite_ThePageNamesTheNewMember_AndDropsTheCode()
    {
        await _state.MakeAsync(Never);
        _server.MarkUsed(_server.Items[0].Id, "anna");

        await TickSecondsAsync(InvitesPageState.PollSeconds);

        Assert.Equal(InviteStage.Used, _state.Stage);
        Assert.Equal("anna", _state.UsedBy);
        Assert.Null(_state.Link);
    }

    [Fact]
    public async Task WhenTheTimeIsOver_TheInviteIsExpired_AndTheCodeIsDropped()
    {
        await _state.MakeAsync(Never);

        await TickSecondsAsync(60 * 60 + 1);

        Assert.Equal(InviteStage.Expired, _state.Stage);
        Assert.Null(_state.Link);
    }

    [Fact]
    public async Task CancelTheShownInvite_ShowsCancelled_AndTheListSaysSo()
    {
        await _state.MakeAsync(Never);

        await _state.CancelAsync(_server.Items[0].Id, Never);

        Assert.Equal(InviteStage.Cancelled, _state.Stage);
        Assert.Null(_state.Link);
        Assert.Equal(InviteStates.Cancelled, _state.Invites[0].State);
    }

    [Fact]
    public async Task CancelAnotherInvite_LeavesTheShownOneAlone()
    {
        await _state.MakeAsync(Never);
        await _state.MakeAsync(Never);
        var first = _server.Items[0].Id;

        await _state.CancelAsync(first, Never);

        Assert.Equal(InviteStage.Waiting, _state.Stage);
        Assert.Equal(InviteStub.LinkOf(2), _state.Link);
        Assert.Equal(InviteStates.Cancelled, _state.Invites.Single(i => i.Id == first).State);
    }

    [Fact]
    public async Task CancelAnInviteThatWasUsed_SaysSo_AndChangesNothing()
    {
        await _state.MakeAsync(Never);
        var id = _server.Items[0].Id;
        _server.MarkUsed(id, "anna");

        await _state.CancelAsync(id, Never);

        Assert.Equal("This invite was already used.", _state.Message);
        Assert.Equal(InviteStates.Used, _state.Invites[0].State);
    }

    [Fact]
    public async Task SeveralInvites_CanBeOpenAtOnce()
    {
        _state.Label = "Mum";
        await _state.MakeAsync(Never);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _state.Label = "Dad";
        await _state.MakeAsync(Never);

        Assert.Equal(2, _state.Invites.Count(i => i.State == InviteStates.Waiting));
        Assert.Equal(["Dad", "Mum"], _state.Invites.Select(i => i.Label)); // newest first
    }

    [Fact]
    public async Task LeavingThePage_CancelsNothing_AndForgetsTheCode()
    {
        await _state.MakeAsync(Never);
        _server.Log.Clear();

        _state.Leave();

        Assert.DoesNotContain(_server.Log, line => line.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Equal(InviteStates.Waiting, _server.Items[0].State);
        Assert.Null(_state.Link);
        Assert.Equal(InviteStage.NotStarted, _state.Stage);
    }

    [Fact]
    public async Task NoAddress_ShowsTheServersWords()
    {
        _server.CreateFails = (HttpStatusCode.Conflict, "No home network address was found.");

        await _state.MakeAsync(Never);

        Assert.Equal(InviteStage.Problem, _state.Stage);
        Assert.Equal("No home network address was found.", _state.Message);
        Assert.Null(_state.Link);
    }

    [Fact]
    public async Task ServerOff_ShowsTheCalmMessage_NotAnException()
    {
        _server.IsDown = true;

        await _state.MakeAsync(Never);
        await _state.LoadAsync(Never);

        Assert.Equal(InviteStage.Problem, _state.Stage);
        Assert.NotNull(_state.Message);
        Assert.NotNull(_state.LoadError);
    }

    [Fact]
    public async Task TheSecretCode_IsOnlyInTheLink_NeverInAnyShownText()
    {
        _state.Label = "Mum";
        await _state.MakeAsync(Never);

        var shown = string.Join('|', _state.Invites.Select(i => AdminTexts.InviteName(i) + AdminTexts.InviteStatus(i, _state.Now)))
                    + _state.Message + _state.ShownLabel + _state.TimeLeftText + string.Join('|', _state.Addresses);

        Assert.DoesNotContain(InviteStub.SecretCode, shown, StringComparison.Ordinal);
    }
}
