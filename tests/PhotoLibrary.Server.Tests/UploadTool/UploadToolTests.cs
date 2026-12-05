using System.Net;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.UploadTool;

namespace PhotoLibrary.Server.Tests.UploadTool;

/// <summary>The upload tool, run against the in-memory test server.</summary>
public sealed class UploadToolTests : IAsyncLifetime
{
    private readonly TempFolder _folder = new();
    private ApiTestServer _server = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder.Path);
        _server = new ApiTestServer();
        Assert.Equal(HttpStatusCode.Created, (await _server.SetupAsync()).StatusCode);
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _folder.Dispose();
    }

    [Fact]
    public async Task NewPhotos_AreUploadedAndConfirmed()
    {
        AddFile("IMG_0001.jpg", TestImages.Jpeg(400, 300));
        AddFile("IMG_0002.jpg", TestImages.Jpeg(300, 200));

        var summary = await RunToolAsync();

        Assert.Equal(2, summary.Found);
        Assert.Equal(2, summary.Uploaded);
        Assert.Empty(summary.NotSaved);
        Assert.Equal(2, await CountAssetsOnServerAsync());
    }

    [Fact]
    public async Task PhotosAlreadyOnServer_AreNotUploadedAgain()
    {
        AddFile("IMG_0001.jpg", TestImages.Jpeg(400, 300));
        AddFile("IMG_0002.jpg", TestImages.Jpeg(300, 200));
        await RunToolAsync();

        var second = await RunToolAsync();

        Assert.Equal(2, second.AlreadyOnServer);
        Assert.Equal(0, second.Uploaded);
        Assert.Equal(2, await CountAssetsOnServerAsync());
    }

    [Fact]
    public async Task SamePhotoTwiceInFolder_IsUploadedOnce()
    {
        var photo = TestImages.Jpeg(400, 300);
        AddFile("IMG_0001.jpg", photo);
        AddFile("IMG_0001 (copy).jpg", photo);

        var summary = await RunToolAsync();

        Assert.Equal(1, summary.SameFileInFolder);
        Assert.Equal(1, summary.Uploaded);
        Assert.Equal(1, await CountAssetsOnServerAsync());
    }

    [Fact]
    public async Task BigFile_IsSentInSeveralPieces()
    {
        var photo = TestImages.Jpeg(1200, 900);
        AddFile("IMG_0001.jpg", photo);
        Assert.True(photo.Length > 3 * 1000, "The photo must be bigger than 3 pieces");

        var summary = await RunToolAsync(chunkSizeBytes: 1000);

        Assert.Equal(1, summary.Uploaded);
        var savedPath = await _server.WithDatabaseAsync((db, _) => db.Assets.Select(a => a.RelativePath).SingleAsync());
        Assert.Equal(photo, await File.ReadAllBytesAsync(Path.Combine(_server.StorageRoot, savedPath))); // put back together correctly
    }

    [Fact]
    public async Task FileTheServerRefuses_IsReportedAsNotSaved()
    {
        AddFile("IMG_0001.jpg", TestImages.Jpeg(400, 300));
        AddFile("not-a-photo.jpg", "this is text, not a picture"u8.ToArray());

        var summary = await RunToolAsync();

        Assert.Equal(1, summary.Uploaded);
        var notSaved = Assert.Single(summary.NotSaved);
        Assert.Equal("not-a-photo.jpg", notSaved.RelativePath);
        Assert.Contains("did not keep it", notSaved.Reason);
    }

    [Fact]
    public async Task OtherFiles_AreIgnored()
    {
        AddFile("IMG_0001.jpg", TestImages.Jpeg(400, 300));
        AddFile("desktop.ini", "[.ShellClassInfo]"u8.ToArray());
        AddFile("notes.txt", "holiday"u8.ToArray());

        var summary = await RunToolAsync();

        Assert.Equal(1, summary.Found);
        Assert.Equal(2, summary.Ignored);
        Assert.Equal(1, await CountAssetsOnServerAsync());
    }

    [Fact]
    public async Task Subfolders_AreUsedOnlyWithRecursive()
    {
        AddFile(Path.Combine("2024", "IMG_0001.jpg"), TestImages.Jpeg(400, 300));

        Assert.Equal(0, (await RunToolAsync()).Found);
        Assert.Equal(1, (await RunToolAsync(recursive: true)).Uploaded);
    }

    [Fact]
    public async Task WrongPassword_GivesClearError()
    {
        AddFile("IMG_0001.jpg", TestImages.Jpeg(400, 300));

        var error = await Assert.ThrowsAsync<UploadToolException>(() => RunToolAsync(password: "wrong password"));

        Assert.StartsWith("Login failed (401)", error.Message);
    }

    [Fact]
    public async Task ExpiredLogin_IsRenewedAutomatically()
    {
        AddFile("IMG_0001.jpg", TestImages.Jpeg(400, 300));
        AddFile("IMG_0002.jpg", TestImages.Jpeg(300, 200));

        // Just before the first upload, 20 minutes pass: the 15-minute access token runs out.
        var timePassed = false;
        var log = new LineWatcher(line =>
        {
            if (!timePassed && line.StartsWith("Uploading", StringComparison.Ordinal))
            {
                _server.Clock.Advance(TimeSpan.FromMinutes(20));
                timePassed = true;
            }
        });

        var summary = await RunToolAsync(log: log);

        Assert.True(timePassed);
        Assert.Equal(2, summary.Uploaded);
        Assert.Empty(summary.NotSaved);
    }

    // ---- helpers ----

    private void AddFile(string relativePath, byte[] bytes)
    {
        var path = Path.Combine(_folder.Path, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private Task<UploadSummary> RunToolAsync(
        bool recursive = false, int chunkSizeBytes = 8 * 1024 * 1024, string password = ApiTestServer.AdminPassword, TextWriter? log = null)
    {
        var options = new UploadToolOptions(
            Server: _server.Client.BaseAddress!,
            UserName: ApiTestServer.AdminName,
            Folder: _folder.Path,
            Recursive: recursive,
            DeviceName: "Test PC",
            ChunkSizeBytes: chunkSizeBytes,
            CheckBatchSize: UploadToolOptions.DefaultCheckBatchSize);

        return new FolderUploader(_server.Client, log ?? TextWriter.Null).RunAsync(options, password, CancellationToken.None);
    }

    private Task<int> CountAssetsOnServerAsync() =>
        _server.WithDatabaseAsync((db, _) => db.Assets.CountAsync());

    /// <summary>A log that calls <paramref name="onLine"/> for every line the tool writes.</summary>
    private sealed class LineWatcher(Action<string> onLine) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            onLine(value ?? "");
            base.WriteLine(value);
        }
    }
}
