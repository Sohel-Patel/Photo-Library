using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// FFmpeg and ffprobe on this computer, for check 2.7: they make the test clips and tell what size a video really has
/// (the truth the posters are compared with). The server finds FFmpeg by itself; this is only the check's own copy.
/// </summary>
public sealed class FfmpegTools
{
    private FfmpegTools(string ffmpeg, string ffprobe)
    {
        Ffmpeg = ffmpeg;
        Ffprobe = ffprobe;
    }

    public string Ffmpeg { get; }

    public string Ffprobe { get; }

    /// <summary>Looks for ffmpeg and ffprobe on the PATH. Null when one of them is missing.</summary>
    public static FfmpegTools? FindOnPath(string? pathVariable = null)
    {
        var ffmpeg = FindOnPath("ffmpeg", pathVariable);
        var ffprobe = FindOnPath("ffprobe", pathVariable);
        return ffmpeg is null || ffprobe is null ? null : new FfmpegTools(ffmpeg, ffprobe);
    }

    private static string? FindOnPath(string name, string? pathVariable)
    {
        var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var entry in (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var file = Path.Combine(entry.Trim().Trim('"'), fileName);
                if (File.Exists(file))
                {
                    return Path.GetFullPath(file);
                }
            }
            catch (ArgumentException)
            {
                // A PATH entry that cannot be a folder name: ignore it.
            }
        }

        return null;
    }

    /// <summary>
    /// A made-up test clip (FFmpeg's "testsrc" picture, H.264 so every browser plays it).
    /// <paramref name="turnedBy90"/>: saved as <paramref name="width"/> x <paramref name="height"/> with the "turn 90 degrees"
    /// flag, like a phone video held upright: people see it <paramref name="height"/> wide and <paramref name="width"/> high.
    /// </summary>
    public async Task MakeClipAsync(
        string file, double seconds, int width, int height, bool turnedBy90, CancellationToken cancellationToken, string encoder = "libx264")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var plain = turnedBy90 ? file + ".plain.mp4" : file;
        var duration = seconds.ToString(CultureInfo.InvariantCulture);
        await RunAsync(Ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $"testsrc=size={width}x{height}:rate=25:duration={duration}",
            .. EncoderArguments(encoder), plain], cancellationToken);

        if (turnedBy90)
        {
            await RunAsync(Ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-display_rotation", "90", "-i", plain, "-c", "copy", file], cancellationToken);
            File.Delete(plain);
        }
    }

    /// <summary>
    /// How FFmpeg is asked for one kind of file: <c>libx264</c> (H.264), <c>libx265</c> (HEVC, marked "hvc1" like an iPhone video) or
    /// <c>mjpeg</c> (with a very short clip and a .jpg name: a plain photo).
    /// </summary>
    public static IReadOnlyList<string> EncoderArguments(string encoder) => encoder switch
    {
        "libx265" => ["-c:v", encoder, "-pix_fmt", "yuv420p", "-tag:v", "hvc1", "-x265-params", "log-level=error"],
        "mjpeg" => ["-c:v", encoder, "-pix_fmt", "yuvj420p", "-frames:v", "1", "-update", "1"],
        _ => ["-c:v", encoder, "-pix_fmt", "yuv420p"],
    };

    /// <summary>The codec of the first video stream, as ffprobe names it ("h264", "hevc").</summary>
    public async Task<string> ReadCodecAsync(string file, CancellationToken cancellationToken) =>
        (await RunAsync(Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name", "-of", "csv=p=0", "file:" + file],
            cancellationToken)).Trim();

    /// <summary>Cuts a file in half: an MP4 without its end (where the index is) cannot be read by anything.</summary>
    public static async Task CutInHalfAsync(string file, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(file, cancellationToken);
        await File.WriteAllBytesAsync(file, bytes.AsMemory(0, bytes.Length / 2).ToArray(), cancellationToken);
    }

    /// <summary>The size people see (a phone video held upright is higher than wide), asked from ffprobe.</summary>
    public async Task<(int Width, int Height)> ReadUprightSizeAsync(string file, CancellationToken cancellationToken)
    {
        var json = await RunAsync(Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height:stream_side_data=rotation:stream_tags=rotate",
            "-of", "json", "file:" + file], cancellationToken);
        return UprightSize(json) ?? throw new VisualCheckException($"ffprobe found no video picture in {Path.GetFileName(file)}.");
    }

    /// <summary>
    /// The upright size from ffprobe's JSON: width and height of the first video stream, swapped when the video is turned
    /// by 90 or 270 degrees (a "rotation" side-data entry, or the old "rotate" tag). Null when there is no video stream.
    /// </summary>
    public static (int Width, int Height)? UprightSize(string ffprobeJson)
    {
        using var document = JsonDocument.Parse(ffprobeJson);
        if (!document.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
        {
            return null;
        }

        var stream = streams[0];
        var width = stream.GetProperty("width").GetInt32();
        var height = stream.GetProperty("height").GetInt32();

        var rotation = 0.0;
        if (stream.TryGetProperty("side_data_list", out var sideData))
        {
            foreach (var entry in sideData.EnumerateArray())
            {
                if (entry.TryGetProperty("rotation", out var value) && value.TryGetDouble(out var degrees))
                {
                    rotation = degrees;
                }
            }
        }

        if (rotation == 0 && stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var rotate)
            && double.TryParse(rotate.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var oldStyle))
        {
            rotation = oldStyle;
        }

        var turned = Math.Abs(Math.Round(rotation)) % 180 == 90;
        return turned ? (height, width) : (width, height);
    }

    // Runs a program without a shell (ArgumentList) and returns what it printed; a non-zero exit code is an error.
    private static async Task<string> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new VisualCheckException($"Cannot start {program}.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            throw new VisualCheckException($"{Path.GetFileName(program)} failed (exit code {process.ExitCode}): {(await errors).Trim()}");
        }

        return await output;
    }
}
