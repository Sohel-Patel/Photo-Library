using PhotoLibrary.UI.Account;

namespace PhotoLibrary.UI.Tests.Admin;

public sealed class ChangePasswordStateTests
{
    private static readonly CancellationToken Never = CancellationToken.None;

    private readonly AdminStub _server = new();
    private readonly ChangePasswordState _state;

    public ChangePasswordStateTests() =>
        _state = new ChangePasswordState(new PasswordClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") }));

    private void Fill(string current = "my old password", string next = "my brand new password", string repeat = "my brand new password")
    {
        _state.CurrentPassword = current;
        _state.NewPassword = next;
        _state.RepeatPassword = repeat;
    }

    [Fact]
    public async Task Good_ChangesIt_SaysSo_AndForgetsThePasswords()
    {
        Fill();

        await _state.SubmitAsync(Never);

        Assert.Equal("Your password is changed. Your other phones and browsers are signed out.", _state.Done);
        Assert.Equal("", _state.CurrentPassword);
        Assert.Equal("", _state.NewPassword);
        Assert.Equal("", _state.RepeatPassword);
        Assert.Contains("POST /api/v1/auth/password", _server.Log);
    }

    [Fact]
    public async Task TwoDifferentNewPasswords_AreNotSent()
    {
        Fill(repeat: "something else");

        await _state.SubmitAsync(Never);

        Assert.Equal(ChangePasswordState.NotTheSameText, _state.NewError);
        Assert.Null(_state.Done);
        Assert.Empty(_server.Log);
    }

    [Fact]
    public async Task EmptyFields_AreNotSent()
    {
        await _state.SubmitAsync(Never);

        Assert.NotNull(_state.CurrentError);
        Assert.NotNull(_state.NewError);
        Assert.Empty(_server.Log);
    }

    [Fact]
    public async Task WrongCurrentPassword_ShowsTheServersWords_UnderThatField()
    {
        Fill();
        _server.FieldError = ("currentPassword", "The current password is not right.");

        await _state.SubmitAsync(Never);

        Assert.Equal("The current password is not right.", _state.CurrentError);
        Assert.Null(_state.NewError);
        Assert.Null(_state.Done);
        Assert.Equal("my old password", _state.CurrentPassword); // kept, so the person can fix a typo
    }

    [Fact]
    public async Task TooShortNewPassword_ShowsTheServersWords_UnderThatField()
    {
        Fill(next: "short", repeat: "short");
        _server.FieldError = ("newPassword", "Passwords must be at least 8 characters.");

        await _state.SubmitAsync(Never);

        Assert.Equal("Passwords must be at least 8 characters.", _state.NewError);
    }

    [Fact]
    public async Task ServerOff_SaysCannotReach()
    {
        Fill();
        _server.IsDown = true;

        await _state.SubmitAsync(Never);

        Assert.Contains("Cannot reach the server", _state.GeneralError, StringComparison.Ordinal);
        Assert.Null(_state.Done);
    }

    [Fact]
    public async Task ADoneMessage_GoesAwayOnTheNextTry()
    {
        Fill();
        await _state.SubmitAsync(Never);
        Assert.NotNull(_state.Done);

        Fill(next: "x", repeat: "y");
        await _state.SubmitAsync(Never);

        Assert.Null(_state.Done);
    }
}
