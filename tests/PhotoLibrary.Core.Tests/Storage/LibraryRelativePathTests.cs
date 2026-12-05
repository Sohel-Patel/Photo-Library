using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class LibraryRelativePathTests
{
    [Fact]
    public void Library_path_is_split_into_user_year_month_and_file()
    {
        Assert.True(LibraryRelativePath.TryParse("library/suhel/2026/07/IMG_0001 (1).jpg", out var parts));

        Assert.Equal(new LibraryRelativePath("suhel", 2026, 7, "IMG_0001 (1).jpg"), parts);
    }

    [Theory]
    [InlineData("library/suhel/2026/07")]                  // no file
    [InlineData("library/suhel/2026/IMG.jpg")]             // no month folder
    [InlineData("library/suhel/2026/07/extra/IMG.jpg")]    // one folder too many
    [InlineData("library/IMG.jpg")]
    public void Path_with_wrong_number_of_folders_is_refused(string relativePath)
    {
        Assert.False(LibraryRelativePath.TryParse(relativePath, out _));
    }

    [Theory]
    [InlineData("library/suhel/2026/13/IMG.jpg")] // month 13
    [InlineData("library/suhel/2026/00/IMG.jpg")] // month 0
    [InlineData("library/suhel/2026/7/IMG.jpg")]  // month must have 2 digits, like the folders the server makes
    [InlineData("library/suhel/26/07/IMG.jpg")]   // year must have 4 digits
    [InlineData("library/suhel/year/07/IMG.jpg")]
    public void Path_with_wrong_year_or_month_is_refused(string relativePath)
    {
        Assert.False(LibraryRelativePath.TryParse(relativePath, out _));
    }

    [Theory]
    [InlineData("thumbs/ab/2026/07/IMG.jpg")]
    [InlineData("library/../2026/07/IMG.jpg")]
    [InlineData("library//2026/07/IMG.jpg")]
    [InlineData("")]
    [InlineData(null)]
    public void Path_outside_library_or_odd_is_refused(string? relativePath)
    {
        Assert.False(LibraryRelativePath.TryParse(relativePath, out _));
    }
}
