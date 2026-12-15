using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// The time rule of check 3.3 step A6l (owner's decision after gate 3.9c): the sharp original after a double tap is judged by the MEDIAN of
/// 3 zooms on 3 different photos (at most 1 second), and any single zoom over 2 seconds still fails. The limits are the plan's; only how
/// they are measured changed.
/// </summary>
public sealed class ZoomTimeRuleTests
{
    private static ZoomSample Zoom(string photo, double totalMs) => new(photo, 10, totalMs - 210, 200, totalMs, 4_000_000);

    [Fact]
    public void ThreeFastZooms_Pass()
    {
        var (passed, text) = ZoomTimeRule.Judge([Zoom("a.jpg", 700), Zoom("b.jpg", 800), Zoom("c.jpg", 650)]);

        Assert.True(passed, text);
        Assert.Contains("median of 3 zooms on 3 photos: 700 ms", text);
    }

    [Fact]
    public void OneSlowZoom_UnderTwoSeconds_DoesNotDecide_TheMedianDoes()
    {
        // The 1,090 ms of the gate's first Oppo run would not fail alone any more, when the other two are fast.
        var (passed, text) = ZoomTimeRule.Judge([Zoom("a.jpg", 1090), Zoom("b.jpg", 700), Zoom("c.jpg", 720)]);

        Assert.True(passed, text);
        Assert.Contains("720 ms", text); // the median
        Assert.Contains("slowest 1090 ms", text);
    }

    [Fact]
    public void MedianOverOneSecond_Fails()
    {
        var (passed, text) = ZoomTimeRule.Judge([Zoom("a.jpg", 1090), Zoom("b.jpg", 1050), Zoom("c.jpg", 700)]);

        Assert.False(passed);
        Assert.Contains("1050 ms, limit 1000", text);
    }

    [Fact]
    public void MedianExactlyOneSecond_Passes()
    {
        Assert.True(ZoomTimeRule.Judge([Zoom("a.jpg", 1000), Zoom("b.jpg", 1000), Zoom("c.jpg", 500)]).Passed);
    }

    [Fact]
    public void OneZoomOverTwoSeconds_Fails_EvenWithAFastMedian()
    {
        var (passed, text) = ZoomTimeRule.Judge([Zoom("a.jpg", 2100), Zoom("b.jpg", 600), Zoom("c.jpg", 650)]);

        Assert.False(passed);
        Assert.Contains("slowest 2100 ms, limit 2000", text);
    }

    [Fact]
    public void AnOriginalThatNeverCame_Fails()
    {
        var never = new ZoomSample("b.jpg", double.NaN, double.NaN, double.NaN, double.PositiveInfinity, 0);

        Assert.False(ZoomTimeRule.Judge([Zoom("a.jpg", 600), never, Zoom("c.jpg", 650)]).Passed);
    }

    [Fact]
    public void FewerThanThreeZooms_Fail_TheyAreNotEnoughToJudge()
    {
        var (passed, text) = ZoomTimeRule.Judge([Zoom("a.jpg", 600), Zoom("b.jpg", 650)]);

        Assert.False(passed);
        Assert.Contains("only 2 zoom(s) on 2 photo(s)", text);
    }

    [Fact]
    public void TheSamePhotoThreeTimes_Fails_ItMustBeThreeDifferentPhotos()
    {
        Assert.False(ZoomTimeRule.Judge([Zoom("a.jpg", 600), Zoom("a.jpg", 650), Zoom("a.jpg", 700)]).Passed);
    }

    [Theory]
    [InlineData(new double[] { 3, 1, 2 }, 2)]
    [InlineData(new double[] { 1090, 700, 720 }, 720)]
    [InlineData(new double[] { 4, 1, 3, 2 }, 2.5)]
    [InlineData(new double[] { 5 }, 5)]
    public void Median_IsTheMiddleValue(double[] values, double expected)
    {
        Assert.Equal(expected, ZoomTimeRule.Median(values));
    }

    [Fact]
    public void Sample_IsSplitInto_Wait_Download_Decode()
    {
        // The gate's first Oppo run: finger up at 1000, asked at 1011, last byte at 1887, decoded and shown at 2090 (page clock).
        var sample = ZoomSample.FromMarks("IMG_1.jpg", fingerUp: 1000, asked: 1011, responseEnd: 1887, loaded: 2090, bytes: 3_984_588);

        Assert.Equal(11, sample.WaitMs);
        Assert.Equal(876, sample.DownloadMs);
        Assert.Equal(203, sample.DecodeMs);
        Assert.Equal(1090, sample.TotalMs);
        Assert.Equal("IMG_1.jpg: 1090 ms = wait 11 + download 876 (3.8 MB) + decode 203", sample.Describe());
    }

    [Fact]
    public void Sample_WithoutRequestTiming_KeepsTheTotal_AndSaysItIsNotSplit()
    {
        var sample = ZoomSample.FromMarks("IMG_2.jpg", fingerUp: 1000, asked: 1010, responseEnd: null, loaded: 1800);

        Assert.Equal(800, sample.TotalMs);
        Assert.True(double.IsNaN(sample.DownloadMs));
        Assert.Contains("not split", sample.Describe());
    }

    [Fact]
    public void CheckThreeThree_UsesTheRule_AndNoLongerJudgesOneZoomAlone()
    {
        var zoom = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "PhotoLibrary.VisualChecks", "Checks", "PhonePhotosCheck.Zoom.cs"));

        Assert.Contains("ZoomTimeRule.Judge(samples)", zoom);
        Assert.Contains("MoreZoomSamplesAsync(", zoom);
        Assert.DoesNotContain("fromLift < 1000", zoom); // the old one-zoom limit
        Assert.Equal(1000, ZoomTimeRule.MedianLimitMs);
        Assert.Equal(2000, ZoomTimeRule.SingleLimitMs);
        Assert.Equal(3, ZoomTimeRule.Samples);
    }

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("PhotoLibrary.slnx not found");
    }
}
