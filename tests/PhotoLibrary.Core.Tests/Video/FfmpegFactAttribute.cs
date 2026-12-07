using System.Diagnostics;
using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Core.Tests.Video;

/// <summary>
/// A test that needs the real FFmpeg. When FFmpeg is not installed, the test is skipped (not failed),
/// so everyone can run <c>dotnet test</c>.
/// </summary>
internal sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        if (RealFfmpeg.Path is null)
        {
            Skip = "FFmpeg is not installed (not on the PATH), so this test is skipped.";
        }
    }
}

/// <summary>The real FFmpeg of this computer, and clips made by it for the tests (no video files in the repository).</summary>
internal static class RealFfmpeg
{
    /// <summary>The ffmpeg found on the PATH. Null: none.</summary>
    public static string? Path { get; } = FfmpegLocator.Locate(setting: null).Path;

    /// <summary>
    /// Makes a clip of moving test patterns. <paramref name="turnedBy90"/>: the file says "turn 90 degrees when playing"
    /// (like a phone video held upright), while the pixels stay sideways.
    /// </summary>
    public static void MakeClip(string filePath, double seconds, int width = 640, int height = 360, bool turnedBy90 = false)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(filePath)!);
        var plain = turnedBy90 ? filePath + ".plain.mp4" : filePath;

        Run("-f", "lavfi", "-i", $"testsrc=size={width}x{height}:rate=25:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", plain);

        if (turnedBy90)
        {
            // Copy the video as it is, only add the "turn" flag.
            Run("-display_rotation", "90", "-i", plain, "-c", "copy", filePath);
            File.Delete(plain);
        }
    }

    private static void Run(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(Path!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"FFmpeg could not make the test clip: {errors}");
    }
}
