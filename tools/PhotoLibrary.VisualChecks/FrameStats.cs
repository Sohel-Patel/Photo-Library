using System.Globalization;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// How smooth a scroll was, from the times (in milliseconds) at which the browser drew its frames.
/// A screen shows about 60 frames per second, so a frame normally takes about 17 ms. A frame that takes much longer
/// is a moment where the page stands still: people see that as a "jerk".
/// </summary>
/// <param name="Frames">How many frames were drawn after the first one.</param>
/// <param name="Seconds">How long the measurement took.</param>
/// <param name="FramesPerSecond">Frames divided by seconds (60 is perfect on a normal screen).</param>
/// <param name="SlowestMs">The longest time between two frames.</param>
/// <param name="SlowFrames">Frames that took longer than <see cref="SlowFrameMs"/>.</param>
public sealed record FrameStats(int Frames, double Seconds, double FramesPerSecond, double SlowestMs, int SlowFrames)
{
    /// <summary>A frame that takes longer than this (3 frames at 60 per second) counts as slow.</summary>
    public const double SlowFrameMs = 50;

    /// <summary>The Phase 2 gate ("scrolls smoothly"): a Release build must draw at least this many frames per second...</summary>
    public const double MinSmoothFramesPerSecond = 55;

    /// <summary>...and no frame may take longer than this many milliseconds.</summary>
    public const double MaxSmoothFrameMs = 100;

    /// <summary>
    /// True when the scroll was smooth enough for the Phase 2 gate: at least <see cref="MinSmoothFramesPerSecond"/>
    /// frames per second and no frame slower than <see cref="MaxSmoothFrameMs"/>. A measurement without frames is not smooth.
    /// </summary>
    public bool IsSmooth => Frames > 0 && FramesPerSecond >= MinSmoothFramesPerSecond && SlowestMs <= MaxSmoothFrameMs;

    /// <summary>The numbers for frames drawn at these times (milliseconds, in order).</summary>
    public static FrameStats From(IReadOnlyList<double> frameTimes)
    {
        if (frameTimes.Count < 2)
        {
            return new FrameStats(0, 0, 0, 0, 0);
        }

        var gaps = frameTimes.Zip(frameTimes.Skip(1), (before, after) => after - before).ToList();
        var seconds = (frameTimes[^1] - frameTimes[0]) / 1000;
        return new FrameStats(
            gaps.Count,
            seconds,
            seconds > 0 ? gaps.Count / seconds : 0,
            gaps.Max(),
            gaps.Count(gap => gap > SlowFrameMs));
    }

    /// <summary>For example "59.8 frames/s, slowest frame 33 ms, 0 frames over 50 ms (478 frames in 8.0 s)".</summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{FramesPerSecond:0.0} frames/s, slowest frame {SlowestMs:0} ms, {SlowFrames} frames over {SlowFrameMs:0} ms ({Frames} frames in {Seconds:0.0} s)");
}
