using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests.Video;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Core.Video;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Thumbnails;

/// <summary>Short helpers for the thumbnail tests.</summary>
internal static class ThumbnailTestData
{
    /// <summary>A server with the admin user created.</summary>
    public static async Task<ApiTestServer> StartAsync(
        IDictionary<string, string?>? extraSettings = null, bool thumbnailJob = false)
    {
        var server = new ApiTestServer(extraSettings: extraSettings, thumbnailJob: thumbnailJob);
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
        return server;
    }

    /// <summary>
    /// Puts a file in the library and a Pending row in the database, as if it had been uploaded.
    /// With <paramref name="fileBytes"/> null, only the row is made.
    /// It does NOT wake the thumbnail job (a real upload does).
    /// </summary>
    /// <param name="deletedAtUtc">Set: the item is in the trash since then (saved in the same write as the row).</param>
    public static async Task<Guid> AddAssetAsync(
        ApiTestServer server,
        byte[]? fileBytes,
        AssetType type = AssetType.Photo,
        string? relativePath = null,
        DateTime? deletedAtUtc = null,
        string ownerName = ApiTestServer.MemberName)
    {
        var id = Guid.NewGuid();
        relativePath ??= $"library/member/2026/12/{id}.{(type == AssetType.Photo ? "jpg" : "mp4")}";

        if (fileBytes is not null)
        {
            var fullPath = Path.Combine(server.StorageRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, fileBytes);
        }

        var ownerId = await server.GetUserIdAsync(ownerName);
        var now = DateTime.UtcNow;
        await server.WithDatabaseAsync(async (db, _) =>
        {
            db.Assets.Add(new Asset
            {
                Id = id,
                OwnerId = ownerId,
                Sha256 = id.ToString("N"), // only has to be different for each asset
                OriginalFileName = Path.GetFileName(relativePath),
                RelativePath = relativePath,
                Type = type,
                MimeType = type == AssetType.Photo ? "image/jpeg" : "video/mp4",
                SizeBytes = fileBytes?.Length ?? 0,
                TakenAtUtc = now,
                TakenAtLocal = now,
                TakenAtSource = DateSource.UploadTime,
                ThumbStatus = ThumbStatus.Pending,
                UploadedAtUtc = now,
                DeletedAtUtc = deletedAtUtc,
            });
            return await db.SaveChangesAsync();
        });

        return id;
    }

    /// <summary>
    /// The pretend FFmpeg of the test server. Calling this also says "FFmpeg was found", as the start-up does
    /// when FFmpeg is installed. (Without this call the server has no FFmpeg, like a fresh test server.)
    /// </summary>
    public static FakeVideoFrameReader FfmpegWasFound(ApiTestServer server)
    {
        server.Factory.Services.GetRequiredService<VideoTools>().SetFound("pretend-ffmpeg", "ffmpeg version fake");
        return (FakeVideoFrameReader)server.Factory.Services.GetRequiredService<IVideoFrameReader>();
    }

    public static Task<Asset> GetAssetAsync(ApiTestServer server, Guid id) =>
        server.WithDatabaseAsync((db, _) => db.Assets.AsNoTracking().SingleAsync(a => a.Id == id));

    public static Task<List<Asset>> AllAssetsAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.Assets.AsNoTracking().ToListAsync());

    public static string ThumbnailPath(ApiTestServer server, Guid id, ThumbnailSize size) =>
        server.Factory.Services.GetRequiredService<ThumbnailPaths>().GetPath(id, size);

    /// <summary>
    /// The background job works on its own time, so a test must wait for it. Checks the condition
    /// again and again (with <paramref name="eachTry"/> in between) and fails the test after <paramref name="timeout"/>.
    /// </summary>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, Action? eachTry = null, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"Waited too long for: {what}");
            }

            eachTry?.Invoke();
            await Task.Delay(50);
        }
    }
}
