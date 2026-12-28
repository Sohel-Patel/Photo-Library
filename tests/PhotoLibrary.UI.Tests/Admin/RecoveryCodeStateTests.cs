using PhotoLibrary.UI.Admin;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>Task 4.10: the "Recovery code" card on the admin's Password page.</summary>
public sealed class RecoveryCodeStateTests
{
    private readonly RecoveryStub _server = new();
    private readonly RecoveryCodeState _state;

    public RecoveryCodeStateTests() =>
        _state = new RecoveryCodeState(new AdminClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") }));

    [Fact]
    public async Task NoCode_SaysSo()
    {
        await _state.LoadAsync(CancellationToken.None);

        Assert.Equal(RecoveryCodeState.NoCodeText, _state.StatusText);
    }

    [Fact]
    public async Task RecoveryCodeState_AsksForTheCurrentPassword()
    {
        await _state.LoadAsync(CancellationToken.None);
        _state.Ask();

        await _state.SubmitAsync(CancellationToken.None); // no password typed
        Assert.NotNull(_state.PasswordError);
        Assert.DoesNotContain(_server.Log, line => line.StartsWith("POST", StringComparison.Ordinal));

        _state.CurrentPassword = "wrong one";
        await _state.SubmitAsync(CancellationToken.None);
        Assert.Equal("The current password is not right.", _state.PasswordError);
        Assert.Null(_state.NewCode);

        _state.CurrentPassword = RecoveryStub.AdminPassword;
        await _state.SubmitAsync(CancellationToken.None);
        Assert.Equal(RecoveryStub.NextCode, _state.NewCode);
        Assert.Equal("", _state.CurrentPassword);
        Assert.StartsWith("You made your recovery code on", _state.StatusText);
    }

    [Fact]
    public async Task NothingIsSent_BeforeMakeANewCodeIsClicked()
    {
        await _state.LoadAsync(CancellationToken.None);
        _state.CurrentPassword = RecoveryStub.AdminPassword;

        await _state.SubmitAsync(CancellationToken.None);

        Assert.Equal(["GET /api/v1/admin/recovery-code"], _server.Log);
    }

    [Fact]
    public async Task Done_WorksOnlyAfterTheBoxIsTicked()
    {
        _state.Ask();
        _state.CurrentPassword = RecoveryStub.AdminPassword;
        await _state.SubmitAsync(CancellationToken.None);

        _state.Close();
        Assert.NotNull(_state.NewCode);

        _state.WrittenDown = true;
        _state.Close();
        Assert.Null(_state.NewCode);
    }

    [Fact]
    public async Task RecoveryCodeState_ForgetsTheCodeWhenThePageIsLeft()
    {
        _state.Ask();
        _state.CurrentPassword = RecoveryStub.AdminPassword;
        await _state.SubmitAsync(CancellationToken.None);

        _state.Leave();

        Assert.Null(_state.NewCode);
    }

    [Fact]
    public void DateText_IsDayMonthYear()
    {
        var text = RecoveryCodeState.DateText(new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc));

        Assert.Matches(@"^2[789] December 2026$", text); // the local day can differ by one
    }
}

public sealed class RecoveryCardRoleTests
{
    [Fact]
    public void RecoveryCard_IsShownToTheAdminOnly()
    {
        static System.Security.Claims.ClaimsPrincipal As(string role) =>
            new(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("role", role)], "test", "name", "role"));

        Assert.True(RecoveryCodeState.IsShownFor(As(PhotoLibrary.Contracts.Auth.Roles.Admin)));
        Assert.False(RecoveryCodeState.IsShownFor(As(PhotoLibrary.Contracts.Auth.Roles.User)));
    }
}
