using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>Task 4.10: the rules of the "Forgot password?" page.</summary>
public sealed class ForgotPasswordStateTests
{
    private readonly RecoveryStub _server = new();
    private readonly ForgotPasswordState _state;

    public ForgotPasswordStateTests() =>
        _state = new ForgotPasswordState(new RecoveryClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") }));

    private void Fill(string userName = RecoveryStub.AdminName, string code = RecoveryStub.RightCode, string password = "a new password", string? repeat = null)
    {
        _state.UserName = userName;
        _state.Code = code;
        _state.NewPassword = password;
        _state.RepeatPassword = repeat ?? password;
    }

    [Fact]
    public async Task ForgotPasswordState_SendsNothingUntilTheFormIsSent()
    {
        Fill();
        Assert.Empty(_server.Log);

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal(["POST /api/v1/auth/recover"], _server.Log);
    }

    [Fact]
    public async Task EmptyFields_AreRefusedBeforeAnyRequest()
    {
        await _state.SubmitAsync(CancellationToken.None);

        Assert.NotNull(_state.UserNameError);
        Assert.NotNull(_state.CodeError);
        Assert.NotNull(_state.NewError);
        Assert.Empty(_server.Log);
    }

    [Fact]
    public async Task NewPasswordsThatDiffer_AreRefusedBeforeAnyRequest()
    {
        Fill(password: "a new password", repeat: "another one!!");

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal(ForgotPasswordState.NotTheSameText, _state.NewError);
        Assert.Empty(_server.Log);
    }

    [Fact]
    public async Task ForgotPasswordState_ShowsOneMessageForWrongNameOrCode()
    {
        Fill(code: "0000-0000-0000-0000-0000");
        await _state.SubmitAsync(CancellationToken.None);
        var wrongCode = _state.GeneralError;

        Fill(userName: "nobody");
        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal(RecoveryTexts.NotRight, wrongCode);
        Assert.Equal(RecoveryTexts.NotRight, _state.GeneralError);
        Assert.Null(_state.NewCode);
    }

    [Fact]
    public async Task TooShortPassword_ShowsTheServersRuleUnderTheField()
    {
        Fill(password: "short");

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Contains("at least 8", _state.NewError);
        Assert.Null(_state.GeneralError);
    }

    [Fact]
    public async Task TooManyTries_SaysWaitAMinute()
    {
        _server.TooManyTries = true;
        Fill();

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal("Too many tries. Wait a minute and try again.", _state.GeneralError);
    }

    [Fact]
    public async Task ServerOff_SaysItCannotBeReached()
    {
        _server.IsDown = true;
        Fill();

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal(AuthSession.CannotReachServer, _state.GeneralError);
    }

    [Fact]
    public async Task ForgotPasswordState_GoToLoginIsOffUntilTheBoxIsTicked()
    {
        Fill();

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal(RecoveryStub.NextCode, _state.NewCode);
        Assert.Equal("", _state.Code); // the used code and the passwords are not kept
        Assert.Equal("", _state.NewPassword);
        Assert.False(_state.CanGoToLogin);
        _state.WrittenDown = true;
        Assert.True(_state.CanGoToLogin);
    }

    [Fact]
    public async Task LeavingThePage_ForgetsTheNewCode()
    {
        Fill();
        await _state.SubmitAsync(CancellationToken.None);

        _state.Leave();

        Assert.Null(_state.NewCode);
    }
}
