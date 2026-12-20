using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.StartupCheck;

/// <summary>
/// Startup check, part (b): library files that no database row points to.
/// <para>
/// How the tests make the "power cut": a first server saves photos the normal way. Then the test changes
/// the disk or the database by hand (deletes a row, copies a file), as a sudden stop could leave it.
/// Then a second server starts on the same storage root, and we look at what the startup check did.
/// </para>
/// </summary>
public sealed class MissingRowTests
{
    // A photo taken on 15 July 2024 at 18:30 in India (+05:30). Saved as library/member/2024/07/IMG_0001.jpg.
    private static readonly byte[] JulyPhoto = TestFiles.Jpeg("2024:07:15 18:30:00", "+05:30");
    private static readonly byte[] OtherJulyPhoto = TestFiles.Jpeg("2024:07:20 09:00:00", "+05:30");

    [Fact]
    public async Task Library_file_without_row_gets_a_new_row_on_start()
    {
        using var storageRoot = new TempFolder();
        Guid adminId;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
            adminId = await first.GetUserIdAsync(ApiTestServer.MemberName);
            await DeleteAllRowsAsync(first); // power cut between "move" and "save row"
        }

        await using var server = new ApiTestServer(storageRoot.Path);

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(adminId, asset.OwnerId);
        Assert.Equal(Hash(JulyPhoto), asset.Sha256);
        Assert.Equal("library/member/2024/07/IMG_0001.jpg", asset.RelativePath);
        Assert.Equal("IMG_0001.jpg", asset.OriginalFileName);
        Assert.Equal(AssetType.Photo, asset.Type);
        Assert.Equal("image/jpeg", asset.MimeType);
        Assert.Equal(JulyPhoto.Length, asset.SizeBytes);
        Assert.Equal(DateSource.Exif, asset.TakenAtSource);
        Assert.Equal(new DateTime(2024, 7, 15, 18, 30, 0), asset.TakenAtLocal);
        Assert.Equal(ThumbStatus.Pending, asset.ThumbStatus);
    }

    [Fact]
    public async Task Adopted_file_is_not_moved_or_changed()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
            await DeleteAllRowsAsync(first);
        }

        await using var server = new ApiTestServer(storageRoot.Path);

        var file = Assert.Single(LibraryFiles(storageRoot.Path));
        Assert.Equal(PhotoPath(storageRoot.Path, "IMG_0001.jpg"), file);
        Assert.Equal(JulyPhoto, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task Adopted_photo_without_date_stays_in_its_folder_month()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            // No date inside: the phone's modified date (3 July 2024) chose the folder library/member/2024/07.
            await UploadAsync(first, (TestFiles.Jpeg(), "screenshot.jpg"));
            await DeleteAllRowsAsync(first);
        }

        await using var server = new ApiTestServer(storageRoot.Path);

        // The phone's date is lost, but the photo stays in July 2024 in the timeline, like its folder.
        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal("library/member/2024/07/screenshot.jpg", asset.RelativePath);
        Assert.Equal((2024, 7), (asset.TakenAtLocal.Year, asset.TakenAtLocal.Month));
    }

    [Fact]
    public async Task Guessed_folder_month_date_is_marked_as_estimate()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (TestFiles.Jpeg(), "screenshot.jpg")); // no date inside; folder 2024/07
            await DeleteAllRowsAsync(first);
        }
        // The file on disk was written today, not in July 2024, so its modified date does not help.

        await using var server = new ApiTestServer(storageRoot.Path);

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(DateSource.FolderMonth, asset.TakenAtSource);
        Assert.Equal(new DateTime(2024, 7, 15, 12, 0, 0), asset.TakenAtUtc);
    }

    [Fact]
    public async Task Modified_date_in_folder_month_is_used_and_marked_as_file_date()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (TestFiles.Jpeg(), "screenshot.jpg")); // no date inside; folder 2024/07
            await DeleteAllRowsAsync(first);
        }
        var modified = new DateTime(2024, 7, 3, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(PhotoPath(storageRoot.Path, "screenshot.jpg"), modified);

        await using var server = new ApiTestServer(storageRoot.Path);

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(DateSource.FileDate, asset.TakenAtSource);
        Assert.Equal(modified, asset.TakenAtUtc);
    }

    [Fact]
    public async Task Extra_copy_of_a_saved_photo_is_deleted_on_start()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
        }
        File.Copy(PhotoPath(storageRoot.Path, "IMG_0001.jpg"), PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.False(File.Exists(PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg")));
        Assert.Single(await AllAssetsAsync(server));
    }

    [Fact]
    public async Task Saved_photo_is_not_touched_when_its_copy_is_deleted()
    {
        using var storageRoot = new TempFolder();
        Asset before;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
            before = Assert.Single(await AllAssetsAsync(first));
        }
        var original = PhotoPath(storageRoot.Path, "IMG_0001.jpg");
        var modifiedBefore = File.GetLastWriteTimeUtc(original);
        File.Copy(original, PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.Equal(JulyPhoto, await File.ReadAllBytesAsync(original));
        Assert.Equal(modifiedBefore, File.GetLastWriteTimeUtc(original));
        var after = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal((before.Id, before.RelativePath), (after.Id, after.RelativePath));
    }

    [Fact]
    public async Task Copy_of_a_photo_in_trash_is_deleted_on_start()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
            await first.WithDatabaseAsync((db, _) =>
                db.Assets.ExecuteUpdateAsync(a => a.SetProperty(x => x.DeletedAtUtc, DateTime.UtcNow)));
        }
        File.Copy(PhotoPath(storageRoot.Path, "IMG_0001.jpg"), PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.False(File.Exists(PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg")));
        Assert.True(File.Exists(PhotoPath(storageRoot.Path, "IMG_0001.jpg"))); // the photo in the trash stays
    }

    [Fact]
    public async Task Two_copies_without_rows_give_one_row_and_one_deleted_file()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
            await DeleteAllRowsAsync(first);
        }
        File.Copy(PhotoPath(storageRoot.Path, "IMG_0001.jpg"), PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        // The first file found is adopted; the second is then a copy of it, and is deleted.
        var asset = Assert.Single(await AllAssetsAsync(server));
        var file = Assert.Single(LibraryFiles(storageRoot.Path));
        Assert.Equal(Path.GetFullPath(Path.Combine(storageRoot.Path, asset.RelativePath)), file, ignoreCase: true);
    }

    [Fact]
    public async Task Copy_is_kept_when_the_saved_photo_file_is_missing()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"));
        }
        // The row still says IMG_0001.jpg, but the only copy of the photo is now under another name.
        File.Move(PhotoPath(storageRoot.Path, "IMG_0001.jpg"), PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.True(File.Exists(PhotoPath(storageRoot.Path, "IMG_0001 (1).jpg")));
        Assert.Equal("library/member/2024/07/IMG_0001.jpg", Assert.Single(await AllAssetsAsync(server)).RelativePath);
        Assert.Contains("1 problems", LastSummary(await server.ReadLogAsync()));
    }

    [Fact]
    public async Task Not_a_photo_file_in_library_is_left_alone()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
        }
        var notes = PhotoPath(storageRoot.Path, "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(notes)!);
        await File.WriteAllTextAsync(notes, "my own notes");

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.Equal("my own notes", await File.ReadAllTextAsync(notes));
        Assert.Empty(await AllAssetsAsync(server));
        Assert.Contains("1 files left alone", LastSummary(await server.ReadLogAsync()));
    }

    [Fact]
    public async Task File_in_unknown_user_folder_is_left_alone()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
        }
        var strangerPhoto = Path.Combine(storageRoot.Path, "library", "stranger", "2024", "07", "IMG_0001.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(strangerPhoto)!);
        await File.WriteAllBytesAsync(strangerPhoto, JulyPhoto);

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.True(File.Exists(strangerPhoto));
        Assert.Empty(await AllAssetsAsync(server));
        Assert.Contains("1 files left alone", LastSummary(await server.ReadLogAsync()));
    }

    [Fact]
    public async Task Locked_file_does_not_stop_the_others()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"), (OtherJulyPhoto, "IMG_0002.jpg"));
            await DeleteAllRowsAsync(first);
        }

        // Another program holds the first file open and lets nobody else read it.
        await using (new FileStream(PhotoPath(storageRoot.Path, "IMG_0001.jpg"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await using var server = new ApiTestServer(storageRoot.Path);

            Assert.Equal("library/member/2024/07/IMG_0002.jpg", Assert.Single(await AllAssetsAsync(server)).RelativePath);
            Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // the server works
            Assert.Contains("1 problems", LastSummary(await server.ReadLogAsync()));
        }

        Assert.True(File.Exists(PhotoPath(storageRoot.Path, "IMG_0001.jpg"))); // left as it was
    }

    [Fact]
    public async Task Adopting_and_deleting_are_logged_at_information_level()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"), (OtherJulyPhoto, "IMG_0002.jpg"));
            await first.WithDatabaseAsync((db, _) => db.Assets.Where(a => a.OriginalFileName == "IMG_0001.jpg").ExecuteDeleteAsync());
        }
        File.Copy(PhotoPath(storageRoot.Path, "IMG_0002.jpg"), PhotoPath(storageRoot.Path, "IMG_0002 (1).jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        var log = await server.ReadLogAsync();
        Assert.Matches(@"\[INF\] Startup check: adopted .*library/member/2024/07/IMG_0001\.jpg", log);
        Assert.Matches(@"\[INF\] Startup check: deleted .*library/member/2024/07/IMG_0002 \(1\)\.jpg", log);
        Assert.Contains("1 files adopted, 1 extra files deleted, 0 files left alone, 0 problems", LastSummary(log));
    }

    [Fact]
    public async Task Library_with_no_problems_changes_nothing()
    {
        using var storageRoot = new TempFolder();
        List<Asset> before;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            await UploadAsync(first, (JulyPhoto, "IMG_0001.jpg"), (OtherJulyPhoto, "IMG_0002.jpg"));
            before = await AllAssetsAsync(first);
        }
        var filesBefore = LibraryFiles(storageRoot.Path).Order().ToList();

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.Equal(
            before.Select(a => (a.Id, a.RelativePath)).Order(),
            (await AllAssetsAsync(server)).Select(a => (a.Id, a.RelativePath)).Order());
        Assert.Equal(filesBefore, LibraryFiles(storageRoot.Path).Order().ToList());
        Assert.Contains("0 files adopted, 0 extra files deleted, 0 files left alone, 0 problems", LastSummary(await server.ReadLogAsync()));
    }

    // ----- Helpers -----

    /// <summary>Sets up the admin and uploads the files the normal way, so they get a row and a library file.</summary>
    private static async Task UploadAsync(ApiTestServer server, params (byte[] File, string Name)[] files)
    {
        var tokens = await server.SetupAndLoginAsync();
        var tus = new TusTestClient(server.Client, tokens.AccessToken);

        foreach (var (file, name) in files)
        {
            var create = await tus.CreateForAsync(file, name);
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(create.Headers.Location!, 0, file)).StatusCode);
        }

        Assert.Equal(files.Length, (await AllAssetsAsync(server)).Count);
    }

    /// <summary>As if the server stopped after "move into library" but before "save row".</summary>
    private static Task<int> DeleteAllRowsAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.Assets.ExecuteDeleteAsync());

    /// <summary>A file in the admin's July 2024 folder.</summary>
    private static string PhotoPath(string storageRoot, string fileName) =>
        Path.Combine(storageRoot, "library", "member", "2024", "07", fileName);

    private static IEnumerable<string> LibraryFiles(string storageRoot) =>
        Directory.EnumerateFiles(Path.Combine(storageRoot, "library"), "*", SearchOption.AllDirectories);

    /// <summary>
    /// The summary line of the last start. Both servers write to the same log file, so we must not
    /// look at the first server's line.
    /// </summary>
    private static string LastSummary(string log) =>
        Regex.Matches(log, "Startup check finished in .*").Last().Value;

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
