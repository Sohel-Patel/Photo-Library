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
    public void FrameStats_NoFrames_IsAllZero()
    {
        Assert.Equal(new FrameStats(0, 0, 0, 0, 0), FrameStats.From([5]));
    }
}
