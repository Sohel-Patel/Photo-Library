using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;
using PhotoLibrary.Core.Tests;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>A pretend network that sends the BODY of every upload piece slowly (real time), like a slow phone link.</summary>
internal sealed class SlowUploadHandler(int bytesPerSecond) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Patch && request.Content is { } content)
        {
            var slow = new SlowContent(content, bytesPerSecond);
            foreach (var header in content.Headers)
            {
                slow.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            request.Content = slow;
        }

        return await base.SendAsync(request, cancellationToken);
    }

    private sealed class SlowContent(HttpContent inner, int bytesPerSecond) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await using var source = await inner.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[Math.Max(1, bytesPerSecond / 20)]; // 20 small writes a second
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await stream.FlushAsync(cancellationToken);
                await Task.Delay(TimeSpan.FromSeconds(read / (double)bytesPerSecond), cancellationToken);
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = inner.Headers.ContentLength ?? -1;
            return length >= 0;
        }
    }
}

/// <summary>
/// A pretend network that cuts the connection on the LAST piece of a file, <paramref name="cuts"/> times: each time the server gets the first
/// half of what was left (so the upload goes forward), then the phone sees a broken connection and no answer.
/// </summary>
internal sealed class CutLastPieceHandler(long fileSize, int cuts) : DelegatingHandler
{
    public int CutsDone { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Patch || CutsDone >= cuts || request.Content is null
            || !request.Headers.TryGetValues("Upload-Offset", out var values) || !long.TryParse(values.First(), out var offset))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        var body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
        if (offset + body.Length != fileSize)
        {
            var whole = Copy(request, body);
            return await base.SendAsync(whole, cancellationToken);
        }

        CutsDone++;
        var half = body.Length / 2;
        if (half > 0)
        {
            using var part = Copy(request, body[..half]);
            using var answer = await base.SendAsync(part, cancellationToken); // the server keeps these bytes; the phone never hears it
        }

        throw new HttpRequestException("The connection was cut (pretend network).");
    }

    private static HttpRequestMessage Copy(HttpRequestMessage request, byte[] body)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = new ByteArrayContent(body) };
        foreach (var header in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        copy.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return copy;
    }
}

/// <summary>A pretend network on which every upload piece breaks at once: no byte ever gets through.</summary>
internal sealed class DeadUploadHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        request.Method == HttpMethod.Patch
            ? throw new HttpRequestException("The connection was cut (pretend network).")
            : base.SendAsync(request, cancellationToken);
}

/// <summary>
/// Gate 3.9c (owner's decision): on the emulator a 60 MB file never reached the server while the check slowed the link to 100 KB/s, and the run
/// said "Backup complete". An 8 MB piece then needs about 84 s, and the app's upload HttpClient kept .NET's default limit of 100 s per request.
/// Now: the upload client has NO overall limit (the engine's own "no progress for 60 s" decides), a timeout or a cut connection never counts as
/// a try (only the server refusing does), and a finished run with items the server did not take says so.
/// These tests use small numbers in real time: 64 KB pieces on a 32 KB/s link (2 s a piece) and a 1 s client limit in place of the 100 s.
/// </summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class SlowLinkTests
{
    private const int Piece = 64 * 1024;
    private const int SlowLink = 32 * 1024;
    private const int BigFile = 300_000; // about 5 pieces

    private static HttpClient Client(EngineHarness h, DelegatingHandler network, TimeSpan timeout)
    {
        network.InnerHandler = new ForwardingHandler(() => h.Server.Http);
        return new HttpClient(network) { BaseAddress = new Uri("http://localhost/"), Timeout = timeout };
    }

    private static async Task<BackupItemInfo> ItemAsync(EngineHarness h) =>
        Assert.Single(await h.Kit.Store.ListAsync(null, includeGone: true, CancellationToken.None));

    private static Task<int> ServerAssetsAsync(EngineHarness h) =>
        h.Server.Server.WithDatabaseAsync(async (db, _) => await db.Assets.CountAsync());

    private static int UploadStarts(EngineHarness h) =>
        h.Faults.Seen.Count(r => r.Method == "POST" && r.Path.TrimEnd('/').EndsWith("/uploads", StringComparison.Ordinal));

    [Fact]
    public async Task PieceSlowerThanTheClientsOwnTimeLimit_StillGetsThrough_PieceByPiece_AndIsNeverATry()
    {
        // The cause of gate 3.9c, with a client that DOES have a per-request limit shorter than one piece needs: every piece is cut. The server
        // keeps the bytes it got, and HEAD shows that the upload moves: that is progress, so the engine goes on (before the fix it counted each cut
        // as a failure "without progress" and ended the run after 5 with "the connection keeps breaking": the file never got through).
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { PieceSizeBytes = Piece });
        h.AddPhoto("DCIM/big.jpg", seed: 7, size: BigFile);
        var engine = h.NewEngine(h.Kit.Store, Client(h, new SlowUploadHandler(SlowLink), TimeSpan.FromSeconds(1)));

        var result = await engine.RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None);

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        var item = await ItemAsync(h);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.Equal(0, item.Tries); // a timeout is never a try
        Assert.True(h.Faults.Count("PATCH") > BigFile / Piece + 1, $"the 1 s limit cut the pieces ({h.Faults.Count("PATCH")} PATCH requests for {BigFile / Piece + 1} pieces)");
        Assert.Equal(1, UploadStarts(h));
        Assert.Equal(1, await ServerAssetsAsync(h));
    }

    [Fact]
    public async Task FullRun_OnASlowLink_WithNoOverallTimeLimit_EndsWithTheBigFileConfirmedOnTheServer()
    {
        // What the app does now (MauiProgram: the upload client has Timeout.InfiniteTimeSpan): every piece takes 2 s, nothing cuts it.
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { PieceSizeBytes = Piece });
        h.AddPhoto("DCIM/big.jpg", seed: 7, size: BigFile);
        var engine = h.NewEngine(h.Kit.Store, Client(h, new SlowUploadHandler(SlowLink), Timeout.InfiniteTimeSpan));

        var result = await engine.RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None);

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal("Backup complete.", result.Message);
        Assert.Equal(1, result.ItemsUploaded);
        var item = await ItemAsync(h);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.Equal(0, item.Tries);
        Assert.Equal(1, UploadStarts(h)); // one upload, never started again
        Assert.Equal(1, await ServerAssetsAsync(h)); // the server has the file
        Assert.Equal(0, await h.Server.Server.WithDatabaseAsync(async (db, _) => await db.Assets.CountAsync(a => a.SizeBytes != BigFile)));
    }

    [Fact]
    public async Task LastPieceCutManyTimes_IsNeverATry_AndTheFileGetsThrough()
    {
        // 12 cuts: more than the engine's 10 "resumes" and more than its 5 failures in a row. Each cut lets half of the rest through.
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { PieceSizeBytes = Piece });
        h.AddPhoto("DCIM/big.jpg", seed: 7, size: BigFile);
        var cutter = new CutLastPieceHandler(BigFile, cuts: 12);
        var engine = h.NewEngine(h.Kit.Store, Client(h, cutter, Timeout.InfiniteTimeSpan));

        var result = await engine.RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None);

        Assert.Equal(12, cutter.CutsDone);
        Assert.Equal(BackupRunKind.Complete, result.Kind);
        var item = await ItemAsync(h);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.Equal(0, item.Tries); // before gate 3.9c a cut last piece counted as a "resume", and 10 of them as a try
        Assert.Equal(1, UploadStarts(h)); // not dropped and started from byte 0 again
        Assert.Equal(1, await ServerAssetsAsync(h));
    }

    [Fact]
    public async Task LinkThatNeverMoves_EndsTheRunAsServerOff_NotAsATry()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { PieceSizeBytes = Piece });
        h.AddPhoto("DCIM/big.jpg", seed: 7, size: BigFile);
        var engine = h.NewEngine(h.Kit.Store, Client(h, new DeadUploadHandler(), Timeout.InfiniteTimeSpan));

        var result = await engine.RunAsync(h.Target, BackupChoice.Everything, h.Progress, CancellationToken.None);

        Assert.Equal(BackupRunKind.ServerOff, result.Kind);
        var item = await ItemAsync(h);
        Assert.Equal(0, item.Tries);
        Assert.NotEqual(BackupItemState.NotAccepted, item.State);
        Assert.Equal(1, (await engine.GetSummaryAsync(CancellationToken.None)).Waiting); // still waiting for the next run
    }
}
