using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests.Setup;

public sealed class ServerInfoStateTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Refresh_SavesTheAnswer_AndTellsTheListeners()
    {
        _app.Server.ServerName = "Family photos";
        var state = new ServerInfoState(new ApiClient(_app.Api));
        var told = 0;
        state.Changed += () => told++;

        await state.RefreshAsync(CancellationToken.None);

        Assert.Equal("Family photos", state.ServerName);
        Assert.True(state.Info!.SetupDone);
        Assert.Equal(1, told);
    }

    [Fact]
    public async Task Refresh_WhenTheServerIsDown_KeepsTheOldAnswer()
    {
        var state = new ServerInfoState(new ApiClient(_app.Api));
        _app.Server.ServerName = "Family photos";
        await state.RefreshAsync(CancellationToken.None);
        var told = 0;
        state.Changed += () => told++;
        _app.Server.IsDown = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => state.RefreshAsync(CancellationToken.None));

        Assert.Equal("Family photos", state.ServerName); // the last answer is still there
        Assert.Equal(0, told);
    }
}
