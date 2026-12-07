using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 2.7 compares every poster with what ffprobe says. The reading of ffprobe's answer is plain logic (no FFmpeg needed here).</summary>
public sealed class FfmpegToolsTests
{
    [Fact]
    public void UprightSize_OfAPlainVideo_IsItsWidthAndHeight()
    {
        var json = """{"streams":[{"width":1920,"height":1080}]}""";

        Assert.Equal((1920, 1080), FfmpegTools.UprightSize(json));
    }

    [Theory]
    [InlineData(-90)]
    [InlineData(90)]
    [InlineData(270)]
    public void UprightSize_OfAVideoTurnedBy90Or270_SwapsWidthAndHeight(int rotation)
    {
        var json = $$"""{"streams":[{"width":3840,"height":2160,"side_data_list":[{"side_data_type":"Display Matrix","rotation":{{rotation}}}]}]}""";

        Assert.Equal((2160, 3840), FfmpegTools.UprightSize(json));
    }

    [Fact]
    public void UprightSize_OfAVideoTurnedBy180_StaysTheSame()
    {
        var json = """{"streams":[{"width":1280,"height":720,"side_data_list":[{"rotation":180}]}]}""";

        Assert.Equal((1280, 720), FfmpegTools.UprightSize(json));
    }

    [Fact]
    public void UprightSize_ReadsTheOldRotateTag_Too()
    {
        var json = """{"streams":[{"width":1280,"height":720,"tags":{"rotate":"90"}}]}""";

        Assert.Equal((720, 1280), FfmpegTools.UprightSize(json));
    }

    [Fact]
    public void UprightSize_WithoutAVideoStream_IsNull()
    {
        Assert.Null(FfmpegTools.UprightSize("""{"streams":[]}"""));
    }

    [Fact]
    public void FfmpegOnThePath_IsFoundOnlyWhenBothProgramsAreThere()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pl-fftools-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var extension = OperatingSystem.IsWindows() ? ".exe" : "";
            File.WriteAllText(Path.Combine(folder, "ffmpeg" + extension), "");
            Assert.Null(FfmpegTools.FindOnPath(folder));

            File.WriteAllText(Path.Combine(folder, "ffprobe" + extension), "");
            var tools = FfmpegTools.FindOnPath(folder);

            Assert.NotNull(tools);
            Assert.Equal(Path.Combine(folder, "ffprobe" + extension), tools.Ffprobe);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
