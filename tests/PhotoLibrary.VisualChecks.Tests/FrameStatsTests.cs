using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The scroll-smoothness numbers of check 2.4.</summary>
public sealed class FrameStatsTests
{
    [Fact]
    public void FrameStats_CountsFramesPerSecondAndTheSlowestFrame()
    {
        // 4 frames 20 ms apart, then one frame that took 120 ms: 5 frames in 0.2 s.
        var stats = FrameStats.From([0, 20, 40, 60, 80, 200]);

        Assert.Equal(5, stats.Frames);
        Assert.Equal(0.2, stats.Seconds, precision: 6);
        Assert.Equal(25, stats.FramesPerSecond, precision: 6);
        Assert.Equal(120, stats.SlowestMs, precision: 6);
        Assert.Equal(1, stats.SlowFrames);
    }

    [Fact]
    public void SmoothScroll_IsSmooth()
    {
        // 60 frames per second, the slowest frame 33 ms.
        Assert.True(new FrameStats(480, 8, 60, 33, 0).IsSmooth);
    }

    [Fact]
    public void SmoothScroll_ExactlyOnTheLimits_IsStillSmooth()
    {
        Assert.True(new FrameStats(440, 8, 55, 100, 3).IsSmooth);
    }

    [Fact]
    public void TooFewFramesPerSecond_IsNotSmooth()
    {
        Assert.False(new FrameStats(430, 8, 54.9, 33, 0).IsSmooth);
    }

    [Fact]
    public void OneVerySlowFrame_IsNotSmooth()
    {
        // Almost 60 frames per second, but the page stood still for 101 ms once.
        Assert.False(new FrameStats(480, 8, 59.9, 101, 1).IsSmooth);
    }

    [Fact]
    public void NoFramesMeasured_IsNotSmooth()
    {
        Assert.False(FrameStats.From([5]).IsSmooth);
    }

    [Fact]
    public void FrameStats_NoFrames_IsAllZero()
    {
        Assert.Equal(new FrameStats(0, 0, 0, 0, 0), FrameStats.From([5]));
    }
}
