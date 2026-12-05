using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public sealed class LibraryPathBuilderTests : IDisposable
{
    private static readonly DateTime December2026 = new(2026, 12, 5, 14, 30, 0);

    private readonly TempFolder _root = new();
    private readonly StorageLayout _layout;
    private readonly LibraryPathBuilder _builder;

    public LibraryPathBuilderTests()
    {
        _layout = new StorageLayout(_root.Path);
        _builder = new LibraryPathBuilder(_layout);
    }

    public void Dispose() => _root.Dispose();

    /// <summary>Puts an empty file in the month folder, so its name is taken.</summary>
    private void CreateExistingFile(string userName, DateTime takenAtLocal, string fileName)
    {
        var folder = _builder.GetMonthFolder(userName, takenAtLocal);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, fileName), "");
    }

    private string FileNameFor(string clientFileName)
    {
        var result = _builder.GetAvailableFilePath("suhel", December2026, clientFileName, CancellationToken.None);
        return Path.GetFileName(result.FullPath);
    }

    [Fact]
    public void Puts_a_photo_in_user_year_and_month_folders()
    {
        var result = _builder.GetAvailableFilePath("suhel", December2026, "IMG_1.jpg", CancellationToken.None);

        Assert.Equal(Path.Combine(_layout.Library, "suhel", "2026", "12", "IMG_1.jpg"), result.FullPath);
        Assert.Equal("library/suhel/2026/12/IMG_1.jpg", result.RelativePath);
    }

    [Fact]
    public void Month_always_has_two_digits()
    {
        var folder = _builder.GetMonthFolder("suhel", new DateTime(2026, 3, 1));

        Assert.Equal(Path.Combine(_layout.Library, "suhel", "2026", "03"), folder);
    }

    [Fact]
    public void Uses_the_local_taken_date()
    {
        // Late on New Year's Eve: must stay in December 2025, not move to 2026.
        var newYearsEve = new DateTime(2025, 12, 31, 23, 30, 0, DateTimeKind.Local);

        var folder = _builder.GetMonthFolder("suhel", newYearsEve);

        Assert.Equal(Path.Combine(_layout.Library, "suhel", "2025", "12"), folder);
    }

    [Fact]
    public void Relative_path_uses_forward_slashes()
    {
        var result = _builder.GetAvailableFilePath("suhel", December2026, "IMG_1.jpg", CancellationToken.None);

        Assert.DoesNotContain('\\', result.RelativePath);
        Assert.StartsWith("library/", result.RelativePath);
    }

    [Fact]
    public void Keeps_the_name_when_there_is_no_clash()
    {
        Assert.Equal("IMG_1.jpg", FileNameFor("IMG_1.jpg"));
    }

    [Fact]
    public void Adds_1_when_the_name_is_taken()
    {
        CreateExistingFile("suhel", December2026, "IMG.jpg");

        Assert.Equal("IMG (1).jpg", FileNameFor("IMG.jpg"));
    }

    [Fact]
    public void Counts_up_when_1_is_also_taken()
    {
        CreateExistingFile("suhel", December2026, "IMG.jpg");
        CreateExistingFile("suhel", December2026, "IMG (1).jpg");

        Assert.Equal("IMG (2).jpg", FileNameFor("IMG.jpg"));
    }

    [Fact]
    public void Name_clash_ignores_upper_and_lower_case()
    {
        CreateExistingFile("suhel", December2026, "img.jpg");

        Assert.Equal("IMG (1).JPG", FileNameFor("IMG.JPG"));
    }

    [Fact]
    public void Same_name_in_another_month_is_not_a_clash()
    {
        CreateExistingFile("suhel", new DateTime(2026, 11, 1), "IMG.jpg");

        Assert.Equal("IMG.jpg", FileNameFor("IMG.jpg"));
    }

    [Fact]
    public void Different_users_get_different_folders()
    {
        var suhel = _builder.GetMonthFolder("suhel", December2026);
        var anna = _builder.GetMonthFolder("anna", December2026);

        Assert.NotEqual(suhel, anna);
        Assert.Equal(Path.Combine(_layout.Library, "anna", "2026", "12"), anna);
    }

    [Fact]
    public void A_client_file_name_cannot_choose_the_folder()
    {
        var result = _builder.GetAvailableFilePath("suhel", December2026, "../../../evil.jpg", CancellationToken.None);

        Assert.Equal("library/suhel/2026/12/evil.jpg", result.RelativePath);
    }

    [Fact]
    public void Does_not_create_any_folders()
    {
        _builder.GetAvailableFilePath("suhel", December2026, "IMG.jpg", CancellationToken.None);

        Assert.False(Directory.Exists(_layout.Library));
    }

    [Fact]
    public void Stops_when_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => _builder.GetAvailableFilePath("suhel", December2026, "IMG.jpg", cts.Token));
    }
}
