using PhotoLibrary.Backup.Remote;
using Xunit.Abstractions;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>
/// The one test with a REAL connection: a real server on a real port, a real TCP connection that is really broken (a reset) in
/// the middle of a PATCH, and a resume from what the server says. The tests in <see cref="TusResumeTests"/> break the request at the
/// client end of an in-memory pipe; this one shows what the server does when the bytes really stop.
/// </summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class RealSocketResumeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task RealConnectionCutInsideAPiece_ResumesFromHead_WithNoSecondStart_AndAnIdenticalFile()
    {
        await using var server = await KestrelServer.StartAsync();
        await using var proxy = CuttingProxy.Start(server.Port);
        using var http = server.NewClient(proxy.Port); // the client only ever talks to the proxy
        var photo = Photos.Make(1, size: 100_000);
        var tus = new TusClient(http, new RemoteOptions { PieceSizeBytes = 20_000 });
        var created = await tus.CreateAsync(new TusNewUpload(photo.Length, "IMG_0001.jpg", Photos.Hash(photo), 1_720_000_000_000), CancellationToken.None);
        Assert.True(created.Ok);
        var path = created.Value!;

        // The 1st answer through the proxy was "created", the 2nd was "piece 1 received". The next request is piece 2: break it 5,000 bytes in.
        proxy.CutInsideRequestAfterAnswer(responseNumber: 2, bytesIntoRequest: 5_000);
        var firstTry = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.True(proxy.WasCut);
        Assert.Equal(ServerProblem.CannotReach, firstTry.Problem); // a broken connection is "network", never "refused"
        Assert.Equal(20_000, firstTry.ConfirmedOffset); // only piece 1 was confirmed
        var head = await HeadWhenTheServerHasLetGoAsync(tus, path);
        output.WriteLine($"After the reset 5,000 bytes into piece 2 the server has {head.Offset} bytes (piece 1 = 20,000).");
        Assert.InRange(head.Offset, 20_000, 25_000);

        var opened = new List<long>();
        var secondTry = await tus.SendAsync(path, head.Offset, photo.Length, Photos.OpenFrom(photo, opened.Add), null, CancellationToken.None);

        Assert.True(secondTry.AllSent);
        Assert.Equal([head.Offset], opened); // the file was opened at the offset the server has, not at 0
        Assert.Equal(1, await server.CountUploadStartsInServerLogAsync()); // the server started ONE upload, before and after the cut
        var check = await new BackupServerClient(http).CheckAsync([Photos.Hash(photo)], CancellationToken.None);
        Assert.Empty(check.Value!.Missing);
        var saved = Assert.Single(Directory.GetFiles(Path.Combine(server.StorageRoot, "library"), "*", SearchOption.AllDirectories));
        Assert.Equal(photo, await File.ReadAllBytesAsync(saved)); // byte for byte the same file
    }

    /// <summary>
    /// The server may still be finishing the broken request for a moment (the file is locked): HEAD is asked again a few times. How many
    /// tries it took is printed, because the engine of 3.7c will have the same short wait after a cut.
    /// </summary>
    private async Task<TusOffset> HeadWhenTheServerHasLetGoAsync(TusClient tus, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            var head = await tus.GetOffsetAsync(path, CancellationToken.None);
            if (head.Ok)
            {
                output.WriteLine($"HEAD worked at try {attempt}.");
                return head.Value!;
            }

            output.WriteLine($"HEAD try {attempt}: {head.Problem} {head.StatusCode} {head.Message}");
            Assert.True(attempt < 20, "HEAD never worked after the cut.");
            await Task.Delay(100);
        }
    }
}
