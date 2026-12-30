using System.Net;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Task 5.4d, found in the attacker review: nothing may still come or go over plain HTTP when the phone has moved to the encrypted address, also not the
/// rest of a big photo or an upload that began before.
/// </summary>
public sealed class PlainRequestTests : IAsyncLifetime
{
    private static readonly Uri Https = new("https://192.168.1.20:5443/");

    private readonly ConnectTestApp _app = new();

    private ServerConnection Connection => _app.Connection;

    private SavedServer Encrypted => Connection.Current! with { Address = Https, Encrypted = true, PublicKey = Convert.ToBase64String(new byte[91]) };

    public async Task InitializeAsync() => await Connection.SaveAsync(
        new SavedServer(new Uri(ConnectTestApp.HomeAddress), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(new byte[91])), CancellationToken.None);

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private async Task<EncryptOutcome> TryToMoveAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        return await Connection.EncryptAsync(Connection.Current!, Https, limit.Token);
    }

    [Theory]
    [InlineData(true)] // read to its end
    [InlineData(false)] // closed before the end
    public async Task BigPhotoOnItsWay_TheMoveWaitsUntilItsBodyIsOver(bool readToTheEnd)
    {
        using var client = _app.NewClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1000]) }));
        var response = await client.GetAsync("api/v1/files/1", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(1000, response.Content.Headers.ContentLength);

        Assert.Equal(EncryptOutcome.Busy, await TryToMoveAsync());

        if (readToTheEnd)
        {
            await (await response.Content.ReadAsStreamAsync()).CopyToAsync(Stream.Null);
        }
        else
        {
            response.Dispose();
        }

        Assert.Equal(EncryptOutcome.Done, await TryToMoveAsync());
    }

    [Fact]
    public async Task AnswerThatWasReadAtOnce_OrIsEmpty_DoesNotStopTheMove()
    {
        using var client = _app.NewClient(new StubHandler(request => request.RequestUri!.AbsolutePath.EndsWith("empty", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") }));

        Assert.Equal("hello", await client.GetStringAsync("api/v1/text"));
        _ = await client.GetAsync("api/v1/empty", HttpCompletionOption.ResponseHeadersRead); // nobody closes it

        Assert.Equal(EncryptOutcome.Done, await TryToMoveAsync());
    }

    [Fact]
    public async Task TypedAddressDuringAnUpload_TheUploadOverHttpIsEndedFirst()
    {
        var upload = new HangingUpload();
        using var client = _app.NewClient(upload);
        var sending = client.PatchAsync("api/v1/uploads/1", new ByteArrayContent(new byte[1000]));
        await upload.Started.Task;

        await Connection.SaveAsync(Encrypted, CancellationToken.None); // what "type the address" and a QR code do

        Assert.True(upload.WasEnded); // before the app was "encrypted"
        await Assert.ThrowsAsync<HttpRequestException>(() => sending); // like a cut connection: the backup goes on from the same byte
        Assert.True(Connection.Current!.Encrypted);
    }

    [Fact]
    public async Task TypedAddressDuringABigPhoto_TheRestIsCut()
    {
        using var client = _app.NewClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1000]) }));
        using var response = await client.GetAsync("api/v1/files/1", HttpCompletionOption.ResponseHeadersRead);
        var body = await response.Content.ReadAsStreamAsync();
        Assert.Equal(10, await body.ReadAsync(new byte[10]));

        await Connection.SaveAsync(Encrypted, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAnyAsync<IOException>(() => body.ReadAsync(new byte[10]).AsTask());
        Assert.True(Connection.Current!.Encrypted);
    }

    [Fact]
    public async Task NewPlainAddressOfAPlainServer_CutsNothing()
    {
        using var running = await Connection.BeginPlainRequestAsync(CancellationToken.None);

        await Connection.SaveAsync(Connection.Current! with { Address = new Uri("http://192.168.1.33:5080/") }, CancellationToken.None);

        Assert.False(running.Cut.IsCancellationRequested);
    }

    /// <summary>A server that takes the upload and does not answer until the phone gives up.</summary>
    private sealed class HangingUpload : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool WasEnded { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                WasEnded = true;
            }

            throw new InvalidOperationException("never");
        }
    }
}
