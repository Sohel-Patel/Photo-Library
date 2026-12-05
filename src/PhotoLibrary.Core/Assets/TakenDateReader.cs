using System.Globalization;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;

namespace PhotoLibrary.Core.Assets;

/// <summary>
/// Finds when a photo or video was taken. Best source first:
/// <list type="number">
/// <item>The date inside the file: EXIF "DateTimeOriginal" for photos, the QuickTime "created" time for videos.</item>
/// <item>The file's modified date on the phone (the phone sends it with the upload).</item>
/// <item>The upload time.</item>
/// </list>
/// The file itself is only read, never changed.
/// </summary>
public sealed class TakenDateReader
{
    /// <summary>Dates before this year are treated as wrong (for example a camera with an empty clock battery).</summary>
    private const int MinValidYear = 1970;

    /// <summary>The longest time zone offset in the world is +14:00.</summary>
    private static readonly TimeSpan MaxOffset = TimeSpan.FromHours(14);

    private static readonly string[] ExifDateFormats =
    [
        "yyyy:MM:dd HH:mm:ss",  // the EXIF standard
        "yyyy-MM-dd HH:mm:ss",  // some apps use dashes
        "yyyy:MM:dd HH:mm",     // some apps leave out the seconds
    ];

    private readonly TimeZoneInfo _serverTimeZone;

    /// <param name="serverTimeZone">
    /// Used when the file does not say its time zone. On a home server, the server's own time zone
    /// is the best guess, because the photos are usually taken near home.
    /// </param>
    public TakenDateReader(TimeZoneInfo serverTimeZone)
    {
        _serverTimeZone = serverTimeZone;
    }

    /// <param name="filePath">The uploaded file.</param>
    /// <param name="fileModifiedUtc">The file's modified date on the phone, if the phone sent it.</param>
    /// <param name="uploadedAtUtc">When the upload finished. Also used to refuse dates in the future.</param>
    /// <remarks>
    /// The metadata library can only read files synchronously. It reads only the small metadata
    /// parts of the file, so this is quick.
    /// </remarks>
    public TakenDate Read(string filePath, DateTime? fileModifiedUtc, DateTime uploadedAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fromFile = ReadFromMetadata(filePath, uploadedAtUtc);
        if (fromFile is not null)
        {
            return fromFile;
        }

        if (fileModifiedUtc is { } modified)
        {
            var modifiedUtc = DateTime.SpecifyKind(modified, DateTimeKind.Utc);
            if (IsPlausible(modifiedUtc, uploadedAtUtc))
            {
                return FromUtc(modifiedUtc, DateSource.FileDate);
            }
        }

        return FromUtc(DateTime.SpecifyKind(uploadedAtUtc, DateTimeKind.Utc), DateSource.UploadTime);
    }

    /// <summary>The date stored inside the file, or null if there is none (or it is clearly wrong).</summary>
    private TakenDate? ReadFromMetadata(string filePath, DateTime uploadedAtUtc)
    {
        IReadOnlyList<MetadataExtractor.Directory> directories;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            directories = ImageMetadataReader.ReadMetadata(stream);
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            // Broken or unusual metadata must not stop the backup: we fall back to the other dates.
            // Note: IOException also covers a missing file. That cannot happen here, because the
            // caller has just hashed the same file.
            return null;
        }

        return ReadExif(directories, uploadedAtUtc) ?? ReadQuickTime(directories, uploadedAtUtc);
    }

    /// <summary>Photos: EXIF DateTimeOriginal, plus OffsetTimeOriginal if the camera wrote it.</summary>
    private TakenDate? ReadExif(IReadOnlyList<MetadataExtractor.Directory> directories, DateTime uploadedAtUtc)
    {
        foreach (var exif in directories.OfType<ExifSubIfdDirectory>())
        {
            var dateText = exif.GetString(ExifDirectoryBase.TagDateTimeOriginal)?.Trim('\0', ' ');
            if (!DateTime.TryParseExact(dateText, ExifDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            {
                continue;
            }

            // EXIF dates are clock time without a time zone. Newer phones also write the offset
            // (for example "+05:30"); then we know the exact UTC time.
            var offset = TryParseOffset(exif.GetString(ExifDirectoryBase.TagTimeZoneOriginal))
                         ?? _serverTimeZone.GetUtcOffset(local);

            var utc = DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
            if (IsPlausible(utc, uploadedAtUtc))
            {
                return new TakenDate(utc, DateTime.SpecifyKind(local, DateTimeKind.Unspecified), DateSource.Exif);
            }
        }

        return null;
    }

    /// <summary>Videos: the "created" time in the movie header. QuickTime stores it in UTC.</summary>
    private TakenDate? ReadQuickTime(IReadOnlyList<MetadataExtractor.Directory> directories, DateTime uploadedAtUtc)
    {
        foreach (var header in directories.OfType<QuickTimeMovieHeaderDirectory>())
        {
            if (header.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var created))
            {
                var utc = DateTime.SpecifyKind(created, DateTimeKind.Utc);
                if (IsPlausible(utc, uploadedAtUtc))
                {
                    return FromUtc(utc, DateSource.Exif);
                }
            }
        }

        return null;
    }

    /// <summary>Makes a TakenDate from a UTC time, using the server's time zone for the local time.</summary>
    private TakenDate FromUtc(DateTime utc, DateSource source)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, _serverTimeZone);
        return new TakenDate(utc, DateTime.SpecifyKind(local, DateTimeKind.Unspecified), source);
    }

    /// <summary>Reads an EXIF offset like "+05:30" or "-08:00". Null if missing or wrong.</summary>
    private static TimeSpan? TryParseOffset(string? text)
    {
        text = text?.Trim('\0', ' ');
        if (text is null || text.Length != 6 || (text[0] != '+' && text[0] != '-'))
        {
            return null;
        }

        if (!TimeSpan.TryParseExact(text[1..], @"hh\:mm", CultureInfo.InvariantCulture, out var offset) || offset > MaxOffset)
        {
            return null;
        }

        return text[0] == '-' ? -offset : offset;
    }

    /// <summary>
    /// A date is believable if it is not too old and not in the future. We allow one day into the
    /// future, because a phone's clock can be a little wrong.
    /// </summary>
    private static bool IsPlausible(DateTime utc, DateTime uploadedAtUtc) =>
        utc.Year >= MinValidYear && utc <= uploadedAtUtc.AddDays(1);
}
