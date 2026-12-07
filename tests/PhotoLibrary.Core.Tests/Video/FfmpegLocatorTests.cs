using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Core.Tests.Video;

public sealed class FfmpegLocatorTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public FfmpegLocatorTests()
    {
        Directory.CreateDirectory(_folder.Path);
    }

    public void Dispose() => _folder.Dispose();

    /// <summary>Makes a folder with a (pretend) ffmpeg file inside. Returns the folder.</summary>
    private string FolderWithFfmpeg(string name)
    {
        var folder = Path.Combine(_folder.Path, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, FfmpegLocator.ExecutableName), "pretend ffmpeg");
        return folder;
    }

    private string EmptyFolder(string name)
    {
        var folder = Path.Combine(_folder.Path, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void EmptySetting_LooksForFfmpegOnThePath()
    {
        var onPath = FolderWithFfmpeg("on-path");
        var path = string.Join(Path.PathSeparator, EmptyFolder("other"), onPath);

        var result = FfmpegLocator.Locate(setting: "", pathVariable: path);

        Assert.True(result.Found);
        Assert.Equal(Path.Combine(onPath, FfmpegLocator.ExecutableName), result.Path);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void EmptySetting_NothingOnThePath_SaysSo()
    {
        var result = FfmpegLocator.Locate(setting: null, pathVariable: EmptyFolder("other"));

        Assert.False(result.Found);
        Assert.False(result.SettingIsWrong); // no FFmpeg is normal: it is optional
        Assert.Equal("FFmpeg not found: it is not on the PATH. Video posters are skipped.", result.Problem);
    }

    [Fact]
    public void FolderSetting_FindsFfmpegInsideIt()
    {
        var folder = FolderWithFfmpeg("my-ffmpeg");

        var result = FfmpegLocator.Locate(setting: folder, pathVariable: "");

        Assert.Equal(Path.Combine(folder, FfmpegLocator.ExecutableName), result.Path);
    }

    [Fact]
    public void FileSetting_UsesThatFile()
    {
        var folder = FolderWithFfmpeg("my-ffmpeg");
        var file = Path.Combine(folder, FfmpegLocator.ExecutableName);

        var result = FfmpegLocator.Locate(setting: file, pathVariable: "");

        Assert.Equal(file, result.Path);
    }

    [Fact]
    public void WrongSetting_MeansNotFound_EvenIfThePathHasOne()
    {
        var onPath = FolderWithFfmpeg("on-path");
        var wrong = Path.Combine(_folder.Path, "no-ffmpeg-here");

        var result = FfmpegLocator.Locate(setting: wrong, pathVariable: onPath);

        Assert.False(result.Found); // the PATH is NOT used as a second chance
        Assert.True(result.SettingIsWrong);
    }

    [Fact]
    public void FolderWithoutFfmpeg_AsSetting_MeansNotFound()
    {
        var result = FfmpegLocator.Locate(setting: EmptyFolder("empty"), pathVariable: FolderWithFfmpeg("on-path"));

        Assert.False(result.Found);
    }

    [Fact]
    public void WrongSetting_LogMessageNamesThePath()
    {
        var wrong = Path.Combine(_folder.Path, "no-ffmpeg-here");

        var result = FfmpegLocator.Locate(setting: wrong, pathVariable: "");

        Assert.Equal(
            $"FFmpeg not found: FfmpegPath is set to '{wrong}' but there is no ffmpeg there. Video posters are skipped.",
            result.Problem);
    }
}
