using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Which files of the phone's Download folder check 3.R deletes at its end. The viewer's Download saves whatever picture is open, not only the
/// long-named one. A file is deleted only when it was NOT there at the start of the run AND has a name of the check's own test library (Android
/// adds "-1" or " (1)" to a name that is taken). Anything else is the owner's and stays.
/// </summary>
public static partial class DownloadCleanup
{
    [GeneratedRegex(@"^(Picture-\d{3}|Clip-001|A-photo-with-a-very-very-long-file-name[A-Za-z-]*)(-\d+| \(\d+\))?\.(jpg|mp4)$")]
    private static partial Regex OwnName();

    public static IReadOnlyList<string> ToDelete(IReadOnlyCollection<string> atStart, IEnumerable<string> atEnd)
    {
        ArgumentNullException.ThrowIfNull(atStart);
        ArgumentNullException.ThrowIfNull(atEnd);
        return [.. atEnd.Where(name => !atStart.Contains(name) && OwnName().IsMatch(name))];
    }
}
