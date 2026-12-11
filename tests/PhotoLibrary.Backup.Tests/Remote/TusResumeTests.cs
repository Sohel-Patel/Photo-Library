using PhotoLibrary.Backup.Remote;
using Xunit.Abstractions;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>
/// A connection that breaks in the middle of a piece, a server that goes away and comes back, a server that restarts on the
/// same storage folder: the upload goes on from the offset the server has, and the file is never sent twice from the start.
/// </summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class TusResumeTests
{
    private readonly ITestOutputHelper _output;

    public TusResumeTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(2, 400)]  // cut in the middle of the second piece
    [InlineData(2, 0)]    // cut before the first byte of the second piece
    [InlineData(5, 100)]  // cut in the middle of the LAST piece
    public async Task ConnectionCutInsideAPiece_HeadSaysHowFar_AndOnlyTheRestIsSent(int cutPiece, int cutAfterBytes)
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 1_000 });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        real.Faults.CutPatch(cutPiece, cutAfterBytes);

        var firstTry = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.Equal(ServerProblem.CannotReach, firstTry.Problem); // a cut is "network", never "refused"
        Assert.Equal((cutPiece - 1) * 1_000L, firstTry.ConfirmedOffset);
        var head = await tus.GetOffsetAsync(path, CancellationToken.None);
        Assert.True(head.Ok);
        _output.WriteLine($"The server has {head.Value!.Offset} bytes after a cut at {cutAfterBytes} bytes into piece {cutPiece}.");
        Assert.InRange(head.Value.Offset, firstTry.ConfirmedOffset, firstTry.ConfirmedOffset + cutAfterBytes);

        var opened = new List<long>();
        var secondTry = await tus.SendAsync(path, head.Value.Offset, photo.Length, Photos.OpenFrom(photo, opened.Add), null, CancellationToken.None);

        Assert.True(secondTry.AllSent);
        Assert.Equal([head.Value.Offset], opened); // the file was opened at the offset the server has, not at 0
        Assert.Equal(1, CountStarts(real)); // one start only: the upload was never started again
        await AssertServerHasItAsync(real, photo);
    }

    [Fact]
    public async Task ServerGoesOffBetweenPieces_ThenComesBack_AndTheUploadGoesOn()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 1_000 });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var firstTry = await tus.SendAsync(
            path, 0, photo.Length, Photos.OpenFrom(photo),
            sent => real.Faults.ServerDown = sent >= 2_000, // the server "goes off" while piece 2 is being sent
            CancellationToken.None);

        Assert.Equal(ServerProblem.CannotReach, firstTry.Problem);
        Assert.True(firstTry.ServerIsOff);
        Assert.Equal(2_000, firstTry.ConfirmedOffset);

        Assert.Equal(ServerProblem.CannotReach, (await tus.GetOffsetAsync(path, CancellationToken.None)).Problem); // still off
        real.Faults.ServerDown = false;
        var head = await tus.GetOffsetAsync(path, CancellationToken.None);
        var secondTry = await tus.SendAsync(path, head.Value!.Offset, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.Equal(2_000, head.Value.Offset);
        Assert.True(secondTry.AllSent);
        await AssertServerHasItAsync(real, photo);
    }

    [Fact]
    public async Task ServerRestartsOnTheSameStorageFolder_TheHalfUploadGoesOnFromTheSavedPath()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var options = new RemoteOptions { PieceSizeBytes = 1_000 };
        var path = (await new TusClient(real.Http, options).CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        real.Faults.CutPatch(3, 0); // two pieces arrive, then the connection breaks
        var firstTry = await new TusClient(real.Http, options).SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);
        Assert.Equal(2_000, firstTry.ConfirmedOffset);

        await real.RestartAsync(); // the server process stops and starts again; a new client with a new login (the app's chain does this)

        var tus = new TusClient(real.Http, options); // "app restart": a new client, only the saved path is known
        var head = await tus.GetOffsetAsync(path, CancellationToken.None);
        Assert.True(head.Ok);
        Assert.Equal(2_000, head.Value!.Offset);
        var secondTry = await tus.SendAsync(path, head.Value.Offset, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.True(secondTry.AllSent);
        await AssertServerHasItAsync(real, photo);
        Assert.Equal(1, CountStarts(real)); // one POST in all, before and after the restart
    }

    [Fact]
    public async Task ServerRestartsWhileTheUploadIsOnItsWay_TheRestartIsOnlyANetworkFailure()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var options = new RemoteOptions { PieceSizeBytes = 1_000 };
        var tus = new TusClient(real.Http, options);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        real.Faults.StallPatch(3, 200);

        var send = tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);
        await real.Faults.StallStarted.Task;
        await real.RestartAsync(); // the server is stopped while a piece is in flight
        var firstTry = await send;

        Assert.True(firstTry.ServerIsOff);
        Assert.Equal(2_000, firstTry.ConfirmedOffset);

        var tusAfter = new TusClient(real.Http, options);
        var head = await tusAfter.GetOffsetAsync(path, CancellationToken.None);
        var secondTry = await tusAfter.SendAsync(path, head.Value!.Offset, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.True(secondTry.AllSent);
        await AssertServerHasItAsync(real, photo);
        Assert.Equal(1, CountStarts(real));
    }

    [Fact]
    public async Task UploadThatFinished_IsGoneForHead_AndOnlyTheCheckSaysTheServerHasTheFile()
    {
        // The app died after the last byte and before it noticed the answer: it must look at assets/check BEFORE it asks HEAD.
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 3_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 1_000 });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        var head = await tus.GetOffsetAsync(path, CancellationToken.None);
        var check = await new BackupServerClient(real.Http).CheckAsync([Photos.Hash(photo)], CancellationToken.None);

        Assert.Equal(ServerProblem.NotFound, head.Problem);
        Assert.Empty(check.Value!.Missing);
    }

    private static TusNewUpload NewUpload(byte[] photo) =>
        new(photo.Length, "IMG_0001.jpg", Photos.Hash(photo), 1_720_000_000_000);

    private static int CountStarts(RealServer real) =>
        real.Faults.Seen.Count(r => r.Method == "POST" && r.Path.EndsWith("/uploads", StringComparison.Ordinal));

    private static async Task AssertServerHasItAsync(RealServer real, byte[] photo)
    {
        var check = await new BackupServerClient(real.Http).CheckAsync([Photos.Hash(photo)], CancellationToken.None);
        Assert.True(check.Ok);
        Assert.Empty(check.Value!.Missing);

        var saved = Directory.GetFiles(Path.Combine(real.StorageRoot, "library"), "*", SearchOption.AllDirectories)
            .Where(f => new FileInfo(f).Length == photo.Length)
            .Single();
        Assert.Equal(photo, await File.ReadAllBytesAsync(saved));
    }
}
