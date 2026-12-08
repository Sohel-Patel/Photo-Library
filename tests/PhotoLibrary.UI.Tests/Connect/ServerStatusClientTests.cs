using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The call for <c>server/status</c>: it gives an outcome, it never throws when the server is off.</summary>
public sealed class ServerStatusClientTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<ServerStatusClient> LoggedInClientAsync()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        return new ServerStatusClient(_app.NewPageClient());
    }

    [Fact]
    public async Task Status_IsReadFromTheServer()
    {
        var client = await LoggedInClientAsync();

        var outcome = await client.GetAsync(CancellationToken.None);

        Assert.True(outcome.Ok);
        var status = Assert.IsType<PhotoLibrary.Contracts.Server.ServerStatusResponse>(outcome.Value);
        Assert.Equal(_app.Server.Status.RoomBytes, status.RoomBytes);
        Assert.Equal("Disk", status.LimitedBy);
        Assert.True(status.UploadsAccepted);
        Assert.Equal(_app.Server.Status.MaxUploadSizeBytes, status.MaxUploadSizeBytes);
        Assert.Equal(["image/jpeg", "video/mp4"], status.AcceptedMimeTypes);
        Assert.Contains("GET /api/v1/server/status +token", _app.Server.Log);
    }

    [Fact]
    public async Task ServerThatIsOff_GivesCannotReach_AndDoesNotThrow()
    {
        var client = await LoggedInClientAsync();
        _app.Server.IsDown = true;

        var outcome = await client.GetAsync(CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.True(outcome.CannotReach);
        Assert.Null(outcome.Value);
    }

    [Fact]
    public async Task WithoutLogin_TheServerSays401()
    {
        await _app.SaveServerAsync();
        var client = new ServerStatusClient(_app.NewClient()); // no token added

        var outcome = await client.GetAsync(CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(401, outcome.StatusCode);
    }
}
