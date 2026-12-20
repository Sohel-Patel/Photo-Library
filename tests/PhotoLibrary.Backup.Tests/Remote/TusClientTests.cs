using System.Net.Http.Json;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>The tus client (start, pieces, HEAD, DELETE, the refusals), against the real server.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class TusClientTests
{
    [Fact]
    public async Task NewUpload_GetsAnAddressThatIsOnlyAPath()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);

        var created = await new TusClient(real.Http).CreateAsync(NewUpload(photo), CancellationToken.None);

        Assert.True(created.Ok);
        Assert.Equal(201, created.StatusCode);
        Assert.True(TusUploadPath.TryAccept(created.Value, out _));
    }

    [Fact]
    public async Task WholeFile_IsSentInPieces_AndTheCheckConfirmsIt()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 1_000 });

        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        var sent = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.True(sent.Ok);
        Assert.True(sent.AllSent);
        Assert.Equal(photo.Length, sent.ConfirmedOffset);
        Assert.Equal(5, real.Faults.Count("PATCH"));
        Assert.Equal([0L, 1000, 2000, 3000, 4000], real.Faults.Seen.Where(r => r.Method == "PATCH").Select(r => r.UploadOffset!.Value));
        await AssertServerHasItAsync(real, photo);
    }

    [Fact]
    public void ThePieceSize_IsEightMegabytes_AndTheNoProgressLimitIsSixtySeconds()
    {
        var defaults = new RemoteOptions();

        Assert.Equal(8 * 1024 * 1024, defaults.PieceSizeBytes);
        Assert.Equal(TimeSpan.FromSeconds(60), defaults.NoProgressLimit);
    }

    [Fact]
    public async Task BigFile_GoesInPiecesOfEightMegabytes_AndTheLastOneIsShorter()
    {
        await using var real = await RealServer.StartAsync();
        var video = Photos.Make(7, size: 20 * 1024 * 1024); // 8 + 8 + 4 MB
        var tus = new TusClient(real.Http);

        var path = (await tus.CreateAsync(NewUpload(video), CancellationToken.None)).Value!;
        var sent = await tus.SendAsync(path, 0, video.Length, Photos.OpenFrom(video), null, CancellationToken.None);

        Assert.True(sent.AllSent);
        var patches = real.Faults.Seen.Where(r => r.Method == "PATCH").ToList();
        Assert.Equal([8L * 1024 * 1024, 8L * 1024 * 1024, 4L * 1024 * 1024], patches.Select(p => p.ContentLength!.Value));
        Assert.Equal([0L, 8L * 1024 * 1024, 16L * 1024 * 1024], patches.Select(p => p.UploadOffset!.Value));
        await AssertServerHasItAsync(real, video);
    }

    [Fact]
    public async Task Progress_CountsUpFromTheStartOfTheFile_AndTheFileIsOpenedOnce()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 200_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 80_000 });
        var seen = new List<long>();
        var opened = new List<long>();

        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo, opened.Add), seen.Add, CancellationToken.None);

        Assert.Equal([0L], opened); // one stream, read straight through: no jumping inside the file
        Assert.Equal(photo.Length, seen[^1]);
        Assert.Equal(seen.Order(), seen); // only goes up
    }

    [Fact]
    public async Task SendingFromTheEnd_SendsNothing_AndIsDone()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);

        var sent = await new TusClient(real.Http).SendAsync("/api/v1/uploads/abc", photo.Length, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.True(sent.AllSent);
        Assert.Empty(real.Faults.Seen);
    }

    [Fact]
    public async Task Head_SaysHowManyBytesTheServerHas()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 3_000);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var atStart = await tus.GetOffsetAsync(path, CancellationToken.None);

        Assert.True(atStart.Ok);
        Assert.Equal(0, atStart.Value!.Offset);
        Assert.Equal(3_000, atStart.Value.Length);
    }

    [Fact]
    public async Task Delete_DropsTheHalfUpload_AndHeadThenSaysNotFound()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var deleted = await tus.DeleteAsync(path, CancellationToken.None);
        var head = await tus.GetOffsetAsync(path, CancellationToken.None);

        Assert.True(deleted.Ok);
        Assert.Equal(ServerProblem.NotFound, head.Problem);
        Assert.Empty(Directory.GetFiles(Path.Combine(real.StorageRoot, "uploads", "tmp")));
    }

    [Fact]
    public async Task AnUploadThatIsGone_IsNotFound_ForHeadAndForSend()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        await tus.DeleteAsync(path, CancellationToken.None);

        var sent = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.Equal(ServerProblem.NotFound, sent.Problem);
        Assert.Equal(0, sent.ConfirmedOffset);
    }

    [Fact]
    public async Task SomeoneElsesUpload_LooksLikeItDoesNotExist()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var path = (await new TusClient(real.Http).CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        await real.Server.CreateUserAsync("anna", "anna has a long password");
        var annaLogin = await real.Server.LoginAsync("anna", "anna has a long password");
        var annaToken = (await annaLogin.Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Auth.TokenResponse>())!.AccessToken;

        var head = await new TusClient(real.NewClient(annaToken)).GetOffsetAsync(path, CancellationToken.None);

        Assert.Equal(ServerProblem.NotFound, head.Problem);
    }

    [Fact]
    public async Task StartingAtTheWrongOffset_IsOffsetChanged_AndNothingIsChangedOnTheServer()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 3_000);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var sent = await tus.SendAsync(path, 1_000, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.Equal(ServerProblem.OffsetChanged, sent.Problem);
        Assert.False(sent.AllSent);
        Assert.Equal(0, (await tus.GetOffsetAsync(path, CancellationToken.None)).Value!.Offset);
    }

    [Fact]
    public async Task LastPieceSent_StillDoesNotMeanTheServerKeptTheFile()
    {
        // The hash told at the start is not the hash of the bytes: the server deletes the file and saves nothing.
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var other = Photos.Make(2);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(new TusNewUpload(photo.Length, "IMG_0001.jpg", Photos.Hash(other), null), CancellationToken.None)).Value!;

        var sent = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);
        var check = await new BackupServerClient(real.Http).CheckAsync([Photos.Hash(other)], CancellationToken.None);

        Assert.True(sent.AllSent); // the tus answer looks fine ...
        Assert.Equal([Photos.Hash(other)], check.Value!.Missing); // ... but the server has nothing: only assets/check tells
    }

    // ----- Refusals when an upload starts -----

    [Fact]
    public async Task Start_ForAFileTheServerHas_IsConflict_WithItsWords()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        await real.Server.AddAssetAsync(adminId, Photos.Hash(photo));

        var created = await new TusClient(real.Http).CreateAsync(NewUpload(photo), CancellationToken.None);

        Assert.Equal(ServerProblem.Conflict, created.Problem);
        Assert.Contains("already have", created.Message);
    }

    [Fact]
    public async Task Start_ForAFileDeletedForeverOnTheServer_IsConflict_WithOtherWords()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        await real.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.DeletedFingerprints.Add(new DeletedFingerprint { OwnerId = adminId, Sha256 = Photos.Hash(photo), DeletedAtUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });

        var created = await new TusClient(real.Http).CreateAsync(NewUpload(photo), CancellationToken.None);

        Assert.Equal(ServerProblem.Conflict, created.Problem);
        Assert.Contains("deleted this file forever", created.Message);
    }

    [Fact]
    public async Task Start_ForAFileLargerThanTheServerTakes_IsTooBig()
    {
        await using var real = await RealServer.StartAsync(new Dictionary<string, string?> { ["MaxUploadSizeMb"] = "1" });
        var tus = new TusClient(real.Http);

        var created = await tus.CreateAsync(new TusNewUpload(2L * 1024 * 1024, "VID_0001.mp4", new string('a', 64), null), CancellationToken.None);

        Assert.Equal(ServerProblem.TooBig, created.Problem);
        Assert.Equal(413, created.StatusCode);
    }

    [Fact]
    public async Task Start_WithNoRoomLeft_IsNoRoom_WithTheServersOwnWords()
    {
        await using var real = await RealServer.StartAsync();
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        await real.Server.SetQuotaAsync(adminId, quotaBytes: 100);
        var photo = Photos.Make(1, size: 300);

        var created = await new TusClient(real.Http).CreateAsync(NewUpload(photo), CancellationToken.None);

        Assert.Equal(ServerProblem.NoRoom, created.Problem);
        Assert.Contains("storage is full", created.Message);
    }

    [Fact]
    public async Task Start_WithABadHash_IsRefused()
    {
        await using var real = await RealServer.StartAsync();

        var created = await new TusClient(real.Http).CreateAsync(new TusNewUpload(300, "IMG.jpg", "not-a-hash", null), CancellationToken.None);

        Assert.Equal(ServerProblem.Refused, created.Problem);
        Assert.Equal(400, created.StatusCode);
    }

    [Fact]
    public async Task Start_WithoutALogin_IsLoginEnded()
    {
        await using var real = await RealServer.StartAsync();

        var created = await new TusClient(real.NewClient(null)).CreateAsync(NewUpload(Photos.Make(1)), CancellationToken.None);

        Assert.Equal(ServerProblem.LoginEnded, created.Problem);
    }

    // ----- The address the server gives -----

    [Theory]
    [InlineData("http://evil.example/api/v1/uploads/abc")]
    [InlineData("//evil.example/api/v1/uploads/abc")]
    [InlineData("/somewhere/else/abc")]
    [InlineData("/api/v1/uploads/abc/../../x")]
    public async Task AnAddressThatIsNotAPlainUploadPath_IsRefused_AndNothingMoreIsSent(string location)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
        {
            Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
        }));
        var tus = new TusClient(handler.ToClient());

        var created = await tus.CreateAsync(NewUpload(Photos.Make(1)), CancellationToken.None);

        Assert.Equal(ServerProblem.UnsafeAddress, created.Problem);
        Assert.Null(created.Value);
        Assert.Single(handler.Requests); // only the start; no request ever went to the strange address
    }

    [Fact]
    public async Task AnUnsafeSavedAddress_IsNeverUsed()
    {
        var handler = StubHandler.Always(HttpStatusCode.NoContent);
        var tus = new TusClient(handler.ToClient());
        var photo = Photos.Make(1);

        var head = await tus.GetOffsetAsync("http://evil.example/api/v1/uploads/abc", CancellationToken.None);
        var sent = await tus.SendAsync("//evil.example/x", 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);
        var deleted = await tus.DeleteAsync("/api/v1/files/abc", CancellationToken.None);

        Assert.Equal(ServerProblem.UnsafeAddress, head.Problem);
        Assert.Equal(ServerProblem.UnsafeAddress, sent.Problem);
        Assert.Equal(ServerProblem.UnsafeAddress, deleted.Problem);
        Assert.Empty(handler.Requests);
    }

    // ----- The phone's own file fails -----

    [Fact]
    public async Task FileThatCannotBeOpened_IsALocalProblem_NotANetworkFailure()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var sent = await tus.SendAsync(path, 0, photo.Length, (_, _) => throw new FileNotFoundException("The photo was deleted."), null, CancellationToken.None);

        Assert.Equal(ServerProblem.LocalFile, sent.Problem);
        Assert.False(sent.ServerIsOff);
        Assert.Equal(0, real.Faults.Count("PATCH"));
    }

    [Fact]
    public async Task FileThatFailsWhileItIsRead_IsALocalProblem_NotANetworkFailure()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 2_000 });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var sent = await tus.SendAsync(path, 0, photo.Length, (_, _) => Task.FromResult<Stream>(new FailingStream(failAfter: 2_500)), null, CancellationToken.None);

        Assert.Equal(ServerProblem.LocalFile, sent.Problem);
        Assert.False(sent.ServerIsOff);
        Assert.Equal(2_000, sent.ConfirmedOffset); // the first piece went through
    }

    [Fact]
    public async Task FileShorterThanItWas_IsALocalProblem()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 3_000);
        var tus = new TusClient(real.Http);
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;

        var sent = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo[..1_000]), null, CancellationToken.None);

        Assert.Equal(ServerProblem.LocalFile, sent.Problem);
    }

    // ----- No progress for too long -----

    [Fact]
    public async Task NoProgressForSixtySeconds_CountsAsANetworkFailure()
    {
        await using var real = await RealServer.StartAsync();
        var time = new FakeTimeProvider();
        var photo = Photos.Make(1, size: 5_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 1_000, Time = time });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        real.Faults.StallPatch(patchNumber: 2, afterBytes: 300);

        var send = tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);
        await real.Faults.StallStarted.Task;
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(send.IsCompleted); // 59 seconds of silence is still fine
        time.Advance(TimeSpan.FromSeconds(2));
        var sent = await send;

        Assert.Equal(ServerProblem.CannotReach, sent.Problem);
        Assert.True(sent.NoProgress);
        Assert.True(sent.ServerIsOff);
        Assert.Equal(1_000, sent.ConfirmedOffset); // the first piece was confirmed, the second was not
    }

    [Fact]
    public async Task SlowButSteadyUpload_IsNotCutByTheWatchdog()
    {
        await using var real = await RealServer.StartAsync();
        var time = new FakeTimeProvider();
        var photo = Photos.Make(1, size: 250_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 250_000, Time = time });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        real.Faults.AfterWrite = _ => time.Advance(TimeSpan.FromSeconds(40)); // 40 s between writes, 160 s in all

        var sent = await tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, CancellationToken.None);

        Assert.True(sent.Ok);
        Assert.True(sent.AllSent);
        await AssertServerHasItAsync(real, photo);
    }

    [Fact]
    public async Task StopWhileSending_IsThrownAsACancel_AndTheServerKeepsWhatItGot()
    {
        await using var real = await RealServer.StartAsync();
        var photo = Photos.Make(1, size: 5_000);
        var tus = new TusClient(real.Http, new RemoteOptions { PieceSizeBytes = 1_000 });
        var path = (await tus.CreateAsync(NewUpload(photo), CancellationToken.None)).Value!;
        real.Faults.StallPatch(patchNumber: 2, afterBytes: 300);
        using var stop = new CancellationTokenSource();

        var send = tus.SendAsync(path, 0, photo.Length, Photos.OpenFrom(photo), null, stop.Token);
        await real.Faults.StallStarted.Task;
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        var head = await tus.GetOffsetAsync(path, CancellationToken.None);
        Assert.True(head.Ok);
        Assert.InRange(head.Value!.Offset, 1_000, 1_300); // the first piece stays; maybe also the bytes of the second that arrived
    }

    // ----- Helpers -----

    private static TusNewUpload NewUpload(byte[] photo) =>
        new(photo.Length, "IMG_0001.jpg", Photos.Hash(photo), 1_720_000_000_000);

    private static async Task AssertServerHasItAsync(RealServer real, byte[] photo)
    {
        var check = await new BackupServerClient(real.Http).CheckAsync([Photos.Hash(photo)], CancellationToken.None);
        Assert.True(check.Ok);
        Assert.Empty(check.Value!.Missing);

        var saved = Directory.GetFiles(Path.Combine(real.StorageRoot, "library"), "*", SearchOption.AllDirectories)
            .Where(f => new FileInfo(f).Length == photo.Length)
            .Single();
        Assert.Equal(photo, await File.ReadAllBytesAsync(saved)); // the original is the same, byte for byte
    }

    /// <summary>A file that reads fine for a while and then fails (a card that was pulled out).</summary>
    private sealed class FailingStream(long failAfter) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= failAfter)
            {
                throw new IOException("The storage card was removed.");
            }

            var n = (int)Math.Min(buffer.Length, failAfter - _position);
            buffer.Span[..n].Clear();
            _position += n;
            return ValueTask.FromResult(n);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
