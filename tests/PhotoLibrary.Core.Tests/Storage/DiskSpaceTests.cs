using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class DiskSpaceTests
{
    [Fact]
    public void Free_space_of_a_real_folder_is_more_than_zero()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);

        var free = new DiskSpace().GetFreeBytes(folder.Path);

        Assert.True(free > 0);
    }
}
