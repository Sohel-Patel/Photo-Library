namespace PhotoLibrary.Core.Video;

/// <summary>Where FFmpeg is, or why it was not found.</summary>
/// <param name="Path">The full path of the ffmpeg file. Null: not found.</param>
/// <param name="Problem">
/// Not found: one sentence for the log that says why, and what happens now ("Video posters are skipped").
/// Null when FFmpeg was found.
/// </param>
/// <param name="SettingIsWrong">
/// True: the FfmpegPath setting is set, but there is no ffmpeg there. That is a mistake of the owner,
/// so the log shows a warning. (Without a setting, no FFmpeg on the PATH is normal: FFmpeg is optional.)
/// </param>
public sealed record FfmpegLocation(string? Path, string? Problem, bool SettingIsWrong = false)
{
    public bool Found => Path is not null;
}

/// <summary>
/// Finds the FFmpeg program, which makes the pictures (posters) of videos.
/// <list type="bullet">
/// <item>The FfmpegPath setting names a folder (ffmpeg is looked for inside it) or the ffmpeg file itself.</item>
/// <item>If the setting is empty, the folders of the PATH are searched.</item>
/// <item>If the setting is set but wrong, FFmpeg counts as "not found". The PATH is NOT searched then:
/// a wrong setting must not be hidden by a different FFmpeg that happens to be installed.</item>
/// </list>
/// </summary>
public static class FfmpegLocator
{
    /// <summary>The file name of FFmpeg on this operating system.</summary>
    public static string ExecutableName => OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    /// <param name="setting">The FfmpegPath setting. Empty or null: search the PATH.</param>
    /// <param name="pathVariable">The PATH variable. Null: the one of this computer. (Tests give their own.)</param>
    public static FfmpegLocation Locate(string? setting, string? pathVariable = null)
    {
        return string.IsNullOrWhiteSpace(setting)
            ? SearchPath(pathVariable ?? Environment.GetEnvironmentVariable("PATH"))
            : UseSetting(setting.Trim());
    }

    private static FfmpegLocation UseSetting(string setting)
    {
        var candidate = TryFullPath(setting);

        if (candidate is not null)
        {
            if (File.Exists(candidate))
            {
                return new FfmpegLocation(candidate, Problem: null);
            }

            var inFolder = Directory.Exists(candidate) ? System.IO.Path.Combine(candidate, ExecutableName) : null;
            if (inFolder is not null && File.Exists(inFolder))
            {
                return new FfmpegLocation(inFolder, Problem: null);
            }
        }

        return new FfmpegLocation(
            Path: null,
            Problem: $"FFmpeg not found: FfmpegPath is set to '{setting}' but there is no ffmpeg there. Video posters are skipped.",
            SettingIsWrong: true);
    }

    private static FfmpegLocation SearchPath(string? pathVariable)
    {
        foreach (var entry in (pathVariable ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var folder = entry.Trim().Trim('"');
            if (folder.Length == 0)
            {
                continue;
            }

            try
            {
                var file = System.IO.Path.Combine(folder, ExecutableName);
                if (File.Exists(file))
                {
                    return new FfmpegLocation(System.IO.Path.GetFullPath(file), Problem: null);
                }
            }
            catch (ArgumentException)
            {
                // A PATH entry with characters that cannot be in a path: ignore it.
            }
        }

        return new FfmpegLocation(null, "FFmpeg not found: it is not on the PATH. Video posters are skipped.");
    }

    private static string? TryFullPath(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
