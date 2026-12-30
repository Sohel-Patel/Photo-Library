using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 3.R's clean-up of the phone's Download folder: only its own new files.</summary>
public sealed class DownloadCleanupTests
{
    [Fact]
    public void NewDownloadsOfTheCheck_AreDeleted()
    {
        string[] atEnd = ["Picture-004.jpg", "Picture-004-3.jpg", "Picture-012 (1).jpg", "A-photo-with-a-very-very-long-file-name-that-goes-on-.jpg", "Clip-001.mp4"];

        Assert.Equal(atEnd, DownloadCleanup.ToDelete([], atEnd));
    }

    [Fact]
    public void FilesThatWereThereBefore_Stay()
    {
        var toDelete = DownloadCleanup.ToDelete(["Picture-004.jpg"], ["Picture-004.jpg", "Picture-004-1.jpg"]);

        Assert.Equal(["Picture-004-1.jpg"], toDelete);
    }

    [Fact]
    public void OtherFiles_Stay_EvenWhenNew()
    {
        Assert.Empty(DownloadCleanup.ToDelete([], ["IMG_1234.jpg", "Picture-of-us.jpg", "Picture-1234.jpg", "Picture-004.png", "statement.pdf"]));
    }
}
