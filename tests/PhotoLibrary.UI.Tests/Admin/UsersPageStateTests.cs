using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.UI.Admin;

namespace PhotoLibrary.UI.Tests.Admin;

public sealed class UsersPageStateTests
{
    private static readonly CancellationToken Never = CancellationToken.None;
    private const long Gb = 1024L * 1024 * 1024;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly AdminStub _server = new();
    private readonly UsersPageState _state;

    public UsersPageStateTests() =>
        _state = new UsersPageState(new AdminClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") }), _clock);


    private async Task AskAsync(UserAction action, Guid id)
    {
        await _state.LoadAsync(Never);
        _state.Ask(action, _state.Users.Single(u => u.Id == id));
    }


    [Fact]
    public async Task UsersPage_WarnsWhenThereIsNoRecoveryCode()
    {
        _server.HasRecoveryCode = false;
        await _state.LoadAsync(Never);
        Assert.True(_state.NoRecoveryCode);

        _server.HasRecoveryCode = true;
        await _state.LoadAsync(Never);
        Assert.False(_state.NoRecoveryCode);
    }

    [Fact]
    public async Task Load_ShowsTheListAndTheNumbersAtTheTop()
    {
        await _state.LoadAsync(Never);

        Assert.False(_state.Loading);
        Assert.Equal(["boss", "Anna", "Ben"], _state.Users.Select(u => u.UserName));
        Assert.NotNull(_state.Overview);
        Assert.Equal(3, _state.Overview!.AccountCount);
    }

    [Fact]
    public async Task Load_ServerOff_SaysSoCalmly()
    {
        _server.IsDown = true;

        await _state.LoadAsync(Never);

        Assert.False(_state.Loading);
        Assert.Contains("Cannot reach the server", _state.LoadError, StringComparison.Ordinal);
        Assert.Empty(_state.Users);
    }

    [Fact]
    public async Task Ask_ChangesNothing_UntilConfirmed()
    {
        await AskAsync(UserAction.TurnOff, AdminStub.AnnaId);

        Assert.Equal(UserAction.TurnOff, _state.Action);
        Assert.DoesNotContain(_server.Log, line => line.StartsWith("POST", StringComparison.Ordinal));

        _state.Cancel();

        Assert.Equal(UserAction.None, _state.Action);
        Assert.DoesNotContain(_server.Log, line => line.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TurnOff_Confirmed_TurnsOff_AndReadsTheListAgain()
    {
        await AskAsync(UserAction.TurnOff, AdminStub.AnnaId);

        await _state.ConfirmAsync(Never);

        Assert.Contains($"POST /api/v1/admin/users/{AdminStub.AnnaId:D}/disable", _server.Log);
        Assert.False(_state.Users.Single(u => u.Id == AdminStub.AnnaId).Enabled);
        Assert.Equal("Anna is turned off.", _state.Notice);
        Assert.Equal(UserAction.None, _state.Action);
    }

    [Fact]
    public async Task TurnOn_Confirmed_TurnsOn()
    {
        _server.Users[1] = _server.Users[1] with { Enabled = false };
        await AskAsync(UserAction.TurnOn, AdminStub.AnnaId);

        await _state.ConfirmAsync(Never);

        Assert.True(_state.Users.Single(u => u.Id == AdminStub.AnnaId).Enabled);
        Assert.Equal("Anna is turned on.", _state.Notice);
    }

    [Fact]
    public async Task Quota_Typed_IsSentInBytes()
    {
        await AskAsync(UserAction.Quota, AdminStub.BenId);
        _state.NoLimit = false;
        _state.QuotaGbText = "2.5";

        await _state.ConfirmAsync(Never);

        Assert.Equal((long)(2.5 * Gb), JsonDocument.Parse(_server.LastBody!).RootElement.GetProperty("quotaBytes").GetInt64());
        Assert.Equal((long)(2.5 * Gb), _state.Users.Single(u => u.Id == AdminStub.BenId).QuotaBytes);
        Assert.Contains("2.5 GB", _state.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Quota_WithACommaAsTheDecimalSign_Works()
    {
        await AskAsync(UserAction.Quota, AdminStub.BenId);
        _state.NoLimit = false;
        _state.QuotaGbText = "1,5";

        await _state.ConfirmAsync(Never);

        Assert.Equal((long)(1.5 * Gb), _state.Users.Single(u => u.Id == AdminStub.BenId).QuotaBytes);
    }

    [Fact]
    public async Task Quota_NoLimitSwitch_SendsNull()
    {
        await AskAsync(UserAction.Quota, AdminStub.AnnaId); // Anna has a limit now
        _state.NoLimit = true;

        await _state.ConfirmAsync(Never);

        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(_server.LastBody!).RootElement.GetProperty("quotaBytes").ValueKind);
        Assert.Null(_state.Users.Single(u => u.Id == AdminStub.AnnaId).QuotaBytes);
        Assert.Contains("no storage limit", _state.Notice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("99999999")]
    public async Task Quota_NotANumber_StaysOpenWithWords_AndSendsNothing(string typed)
    {
        await AskAsync(UserAction.Quota, AdminStub.BenId);
        _state.NoLimit = false;
        _state.QuotaGbText = typed;

        await _state.ConfirmAsync(Never);

        Assert.Equal(UserAction.Quota, _state.Action);
        Assert.Contains("number of GB", _state.FormError, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.Log, line => line.StartsWith("PUT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Quota_BelowWhatIsUsed_IsAllowed_AndTheAdminIsTold()
    {
        await AskAsync(UserAction.Quota, AdminStub.AnnaId); // Anna uses 12 GB
        _state.NoLimit = false;
        _state.QuotaGbText = "10";

        Assert.Equal("Anna already uses 12.0 GB, more than 10.0 GB. Nothing is deleted, but new photos cannot be added.", _state.QuotaWarning);

        await _state.ConfirmAsync(Never);

        Assert.Contains(_server.Log, line => line.StartsWith("PUT ", StringComparison.Ordinal) && line.EndsWith("/quota", StringComparison.Ordinal));
        Assert.Contains("already uses 12.0 GB", _state.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Quota_AboveWhatIsUsed_HasNoWarning()
    {
        await AskAsync(UserAction.Quota, AdminStub.AnnaId);
        _state.NoLimit = false;
        _state.QuotaGbText = "50";

        Assert.Null(_state.QuotaWarning);
    }

    [Fact]
    public async Task Password_TwoDifferentOnes_AreNotSent()
    {
        await AskAsync(UserAction.Password, AdminStub.AnnaId);
        _state.NewPassword = "first new password";
        _state.RepeatPassword = "second new password";

        await _state.ConfirmAsync(Never);

        Assert.Equal("The two passwords are not the same.", _state.FormError);
        Assert.Equal(UserAction.Password, _state.Action);
        Assert.DoesNotContain(_server.Log, line => line.Contains("/password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Password_Empty_IsNotSent()
    {
        await AskAsync(UserAction.Password, AdminStub.AnnaId);

        await _state.ConfirmAsync(Never);

        Assert.Equal("Type the new password.", _state.FormError);
        Assert.DoesNotContain(_server.Log, line => line.Contains("/password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Password_Set_TellsTheAdminToTellTheMember_AndForgetsThePassword()
    {
        await AskAsync(UserAction.Password, AdminStub.AnnaId);
        _state.NewPassword = "a new long password";
        _state.RepeatPassword = "a new long password";

        await _state.ConfirmAsync(Never);

        Assert.Equal("Tell Anna the new password. The phones of Anna are signed out.", _state.Notice);
        Assert.DoesNotContain("a new long password", _state.Notice, StringComparison.Ordinal);
        Assert.Equal("", _state.NewPassword);
        Assert.Equal("", _state.RepeatPassword);
        Assert.Equal(UserAction.None, _state.Action);
    }

    [Fact]
    public async Task Password_ServerSaysTooShort_StaysOpenWithTheServersWords()
    {
        await AskAsync(UserAction.Password, AdminStub.AnnaId);
        _state.NewPassword = "short";
        _state.RepeatPassword = "short";
        _server.FieldError = ("newPassword", "Passwords must be at least 8 characters.");

        await _state.ConfirmAsync(Never);

        Assert.Equal(UserAction.Password, _state.Action);
        Assert.Equal("Passwords must be at least 8 characters.", _state.PasswordFieldError);
        Assert.Null(_state.Notice);
    }

    [Fact]
    public async Task SignOut_SaysHowManyPhones()
    {
        await AskAsync(UserAction.SignOut, AdminStub.AnnaId);

        await _state.ConfirmAsync(Never);

        Assert.Equal("Anna is signed out of 2 phones.", _state.Notice);
    }

    [Fact]
    public async Task SignOut_NoPhones_SaysSo()
    {
        await AskAsync(UserAction.SignOut, AdminStub.BenId);

        await _state.ConfirmAsync(Never);

        Assert.Equal("Ben had no phone logged in. Nothing else changed.", _state.Notice);
    }

    [Fact]
    public async Task Delete_EmptyMember_RemovesTheRow()
    {
        await AskAsync(UserAction.Delete, AdminStub.BenId);

        await _state.ConfirmAsync(Never);

        Assert.DoesNotContain(_state.Users, u => u.Id == AdminStub.BenId);
        Assert.Equal("The account Ben is deleted.", _state.Notice);
    }

    [Fact]
    public async Task Delete_ServerRefuses_ShowsItsWords_AndReadsTheListAgain()
    {
        await AskAsync(UserAction.Delete, AdminStub.BenId);
        _server.Fail = (HttpStatusCode.Conflict, "This account still has 1 photos and videos (0 in the trash). Turn it off instead.");

        await _state.ConfirmAsync(Never);

        Assert.Equal("This account still has 1 photos and videos (0 in the trash). Turn it off instead.", _state.Error);
        Assert.Equal(UserAction.None, _state.Action);
        Assert.Contains(_state.Users, u => u.Id == AdminStub.BenId);
    }

    [Fact]
    public async Task AChange_WhenTheServerIsOff_SaysCannotReach_AndKeepsTheOldList()
    {
        await AskAsync(UserAction.TurnOff, AdminStub.AnnaId);
        _server.IsDown = true;

        await _state.ConfirmAsync(Never);

        Assert.Contains("Cannot reach the server", _state.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asking_ClearsTheOldNotice()
    {
        await AskAsync(UserAction.TurnOff, AdminStub.AnnaId);
        await _state.ConfirmAsync(Never);
        Assert.NotNull(_state.Notice);

        _state.Ask(UserAction.SignOut, _state.Users.Single(u => u.Id == AdminStub.BenId));

        Assert.Null(_state.Notice);
    }

    [Fact]
    public async Task OnlyOneChangeIsSentAtATime()
    {
        await AskAsync(UserAction.TurnOff, AdminStub.AnnaId);

        await Task.WhenAll(_state.ConfirmAsync(Never), _state.ConfirmAsync(Never));

        Assert.Single(_server.Log, line => line.EndsWith("/disable", StringComparison.Ordinal));
    }
}
