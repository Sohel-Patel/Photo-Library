using System.Globalization;
using System.Text.RegularExpressions;
using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What <c>3.9-seed</c> puts on the phone: how many big made-up videos, and how much room is left after everything.</summary>
public sealed record GateSeedPlan(int BigVideos, long BytesPutOnPhone, long FreeAfterBytes);

/// <summary>
/// One upload that went on after a stop: the upload id, the offset the server's HEAD answered (where it went on) and how many seconds
/// the upload had been quiet before that HEAD.
/// </summary>
public sealed record ResumedUpload(string UploadId, long Offset, double QuietSeconds = 0);

/// <summary>What the server's log says about the uploads (task 3.9a, the proof of "resumed, not new").</summary>
public sealed record UploadLogSummary(int Starts, int Heads, int Patches, IReadOnlyList<ResumedUpload> Resumed, int Saved, int NotSaved);

/// <summary>The phone's own numbers: photos + videos that are not still being written, and their bytes.</summary>
public sealed record PhoneMediaCount(int Photos, int Videos, long Bytes)
{
    public int Total => Photos + Videos;
}

/// <summary>
/// The pure parts of the Phase 3 gate helpers <c>3.9-seed</c>, <c>3.9-unseed</c> and <c>3.9-proof</c> (task 3.9a). Tested without a phone.
/// </summary>
public static partial class GateRules
{
    /// <summary>The folders the gate helpers use on the phone. <c>3.9-unseed</c> deletes ONLY these (never a bare DCIM, never the camera folder).</summary>
    public const string PhotosFolder = "/sdcard/DCIM/PL-gate";

    public const string BigFolder = "/sdcard/DCIM/PL-gate-big";

    /// <summary>
    /// How many big videos fit: the largest number from 0 to <paramref name="maxVideos"/> so that the free space minus everything put on the
    /// phone (the photos, the too-big video and the videos) is at least <paramref name="keepFreeBytes"/>. Null when not even ONE video fits
    /// (the helper then stops and says so).
    /// </summary>
    public static GateSeedPlan? ChoosePlan(long freeBytes, long photosBytes, long tooBigBytes, long bigVideoBytes, int maxVideos, long keepFreeBytes)
    {
        for (var videos = Math.Max(0, maxVideos); videos >= 1; videos--)
        {
            var put = photosBytes + tooBigBytes + (videos * bigVideoBytes);
            if (freeBytes - put >= keepFreeBytes)
            {
                return new GateSeedPlan(videos, put, freeBytes - put);
            }
        }

        return null;
    }

    /// <summary>
    /// The start of a made-up video file: a tiny real MP4 clip, then a "free" box (a box that players skip) that says it is
    /// <paramref name="totalBytes"/> long in all. The rest of the box is filled on the phone with random bytes, so every video is different and
    /// still a valid MP4 file. The 64-bit size form is used, because the too-big video is more than 4 GiB.
    /// </summary>
    public static byte[] VideoStart(byte[] smallClip, long totalBytes, ulong uniqueTag)
    {
        const int headerBytes = 16;
        var freeBoxBytes = totalBytes - smallClip.Length;
        if (freeBoxBytes < headerBytes + 8)
        {
            throw new ArgumentOutOfRangeException(nameof(totalBytes), "The video must be bigger than the small clip.");
        }

        using var stream = new MemoryStream();
        stream.Write(smallClip);
        Span<byte> header = stackalloc byte[headerBytes];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, 1); // size 1 = "the real size follows as 64 bits"
        "free"u8.CopyTo(header[4..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(header[8..], (ulong)freeBoxBytes);
        stream.Write(header);
        Span<byte> tag = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(tag, uniqueTag);
        stream.Write(tag);
        return stream.ToArray();
    }

    /// <summary>Free bytes of <c>df -k</c> on the phone (the "Available" column of the last line), or null.</summary>
    public static long? FreeBytes(string dfKilobytesOutput) => BackupCheckRules.FreeKilobytes(dfKilobytesOutput) is { } kilobytes ? kilobytes * 1024 : null;

    /// <summary>
    /// Reads the answer of <c>content query --projection _size:is_pending</c> (one "Row: 0 _size=123, is_pending=0" line per item). Items that are
    /// still being written (<c>is_pending</c> not 0) are left out: the backup does not take them either.
    /// </summary>
    public static (int Count, long Bytes) MediaRows(string contentQueryOutput)
    {
        var count = 0;
        long bytes = 0;
        foreach (Match row in MediaRowRegex().Matches(contentQueryOutput))
        {
            if (row.Groups["pending"].Value != "0")
            {
                continue;
            }

            count++;
            bytes += long.Parse(row.Groups["size"].Value, CultureInfo.InvariantCulture);
        }

        return (count, bytes);
    }

    /// <summary>Reads the lines of <c>sha256sum</c> ("&lt;64 hex characters&gt;  &lt;path&gt;") into hash and file name.</summary>
    public static IReadOnlyList<(string Hash, string FileName)> Sha256Lines(string sha256sumOutput) =>
        [.. Sha256LineRegex().Matches(sha256sumOutput).Select(m => (m.Groups["h"].Value.ToLowerInvariant(), Path.GetFileName(m.Groups["f"].Value.Trim())))];

    /// <summary>
    /// The counts of the Backup tab, from the words of a <c>uiautomator dump</c>: a count's label ("Backed up", "Too big", ...) is followed by
    /// its number ("1,234" or "1,234 ›"). Counts that are not on the screen are not in the answer.
    /// </summary>
    public static IReadOnlyDictionary<string, int> BackupTabCounts(IReadOnlyList<ScreenNode> nodes)
    {
        string[] labels = ["Backed up", "Waiting", "Not accepted", "Too big", "Deleted on the server", "Still being written"];
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var texts = nodes.Select(node => node.Text.Trim()).Where(text => text.Length > 0).ToList();
        for (var i = 0; i + 1 < texts.Count; i++)
        {
            if (!labels.Contains(texts[i], StringComparer.Ordinal) || counts.ContainsKey(texts[i]))
            {
                continue;
            }

            var digits = new string(texts[i + 1].Where(char.IsDigit).ToArray());
            if (digits.Length > 0 && texts[i + 1].All(c => char.IsDigit(c) || c is ',' or '.' or ' ' or ' ' or ' ' or '›' or '>'))
            {
                counts[texts[i]] = int.Parse(digits, CultureInfo.InvariantCulture);
            }
        }

        return counts;
    }

    /// <summary>
    /// Reads the upload lines of the server's log (see <c>UploadLogNote</c> on the server): how many uploads were started (POST, 201), how many
    /// HEAD and PATCH requests, which uploads went on after a stop (a HEAD, then a PATCH whose offset is above 0), and how many files were saved
    /// or not saved ("Saved ..." and "not saved" lines). More starts than files saved + not saved + refused means an upload began again from 0.
    /// </summary>
    public static UploadLogSummary UploadLog(IEnumerable<string> logLines)
    {
        int starts = 0, heads = 0, patches = 0, saved = 0, notSaved = 0;
        var lastSeen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var resumed = new List<ResumedUpload>();
        foreach (var line in logLines)
        {
            var request = UploadRequestRegex().Match(line);
            if (request.Success)
            {
                var method = request.Groups["m"].Value;
                var id = request.Groups["id"].Value;
                var status = int.Parse(request.Groups["s"].Value, CultureInfo.InvariantCulture);
                var moment = LineTime(line);
                if (method == "POST" && id.Length == 0 && status == 201)
                {
                    starts++;
                }
                else if (method == "HEAD" && id.Length > 0)
                {
                    heads++;

                    // The app asks "where are you?" (HEAD) after EVERY first chunk too: that is routine. A real resume is a HEAD after the
                    // upload was quiet for a while (a stop, a cut link, a restart); the HEAD's own answer is the place it goes on from.
                    if (moment is { } now && lastSeen.TryGetValue(id, out var before) && (now - before).TotalSeconds >= ResumeQuietSeconds && request.Groups["n"].Success)
                    {
                        resumed.Add(new ResumedUpload(id, long.Parse(request.Groups["n"].Value, CultureInfo.InvariantCulture), Math.Round((now - before).TotalSeconds, 1)));
                    }
                }
                else if (method == "PATCH" && id.Length > 0)
                {
                    patches++;
                }

                if (moment is { } seen && id.Length > 0)
                {
                    lastSeen[id] = seen;
                }

                continue;
            }

            if (SavedRegex().IsMatch(line))
            {
                saved++;
            }
            else if (NotSavedRegex().IsMatch(line))
            {
                notSaved++;
            }
        }

        return new UploadLogSummary(starts, heads, patches, resumed, saved, notSaved);
    }

    /// <summary>An upload that was quiet for at least this long and then asked "where are you?" (HEAD) has been stopped and goes on.</summary>
    public const double ResumeQuietSeconds = 5;

    /// <summary>The time at the start of a log line ("2026-12-13 17:44:29.123 ..."), or null when the line has none.</summary>
    private static DateTime? LineTime(string line) =>
        line.Length >= 23 && DateTime.TryParseExact(line.AsSpan(0, 23), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : null;

    /// <summary>One photo or video of the phone's list inside the gate folders (<c>DCIM/PL-gate</c> and <c>DCIM/PL-gate-big</c>).</summary>
    public sealed record GateMediaCount(int Listed, int Pending)
    {
        public static GateMediaCount Empty { get; } = new(0, 0);

        public int Total => Listed + Pending;

        public static GateMediaCount operator +(GateMediaCount left, GateMediaCount right) => new(left.Listed + right.Listed, left.Pending + right.Pending);
    }

    /// <summary>
    /// Reads the answer of <c>content query --projection _size:is_pending:relative_path</c> and counts the rows whose folder is one of the
    /// gate folders: how many are listed and how many are still marked as "being written".
    /// </summary>
    public static GateMediaCount GateFolderRows(string contentQueryOutput)
    {
        int listed = 0, pending = 0;
        foreach (Match row in GateRowRegex().Matches(contentQueryOutput))
        {
            var folder = row.Groups["path"].Value.Trim().Trim('/');
            if (folder is not ("DCIM/PL-gate" or "DCIM/PL-gate-big"))
            {
                continue;
            }

            if (row.Groups["pending"].Value == "0")
            {
                listed++;
            }
            else
            {
                pending++;
            }
        }

        return new GateMediaCount(listed, pending);
    }

    /// <summary>
    /// Android's media scan has finished when every gate file is in the phone's list (listed or still marked "being written", which a
    /// copy of a file can stay for good) and the numbers did not change in the last <paramref name="stableReadings"/> readings.
    /// </summary>
    public static bool MediaScanFinished(IReadOnlyList<GateMediaCount> readings, int expectedFiles, int stableReadings = 3)
    {
        ArgumentNullException.ThrowIfNull(readings);
        if (readings.Count < stableReadings)
        {
            return false;
        }

        var last = readings[^1];
        return last.Total >= expectedFiles && readings.Skip(readings.Count - stableReadings).All(reading => reading == last);
    }

    [GeneratedRegex(@"Row: \d+ .*?is_pending=(?<pending>\w+).*?relative_path=(?<path>[^\r\n,]*)")]
    private static partial Regex GateRowRegex();

    [GeneratedRegex(@"Row: \d+ .*?_size=(?<size>\d+).*?is_pending=(?<pending>\d+)")]
    private static partial Regex MediaRowRegex();

    [GeneratedRegex(@"^(?<h>[0-9a-fA-F]{64})\s+(?<f>.+)$", RegexOptions.Multiline)]
    private static partial Regex Sha256LineRegex();

    [GeneratedRegex(@"HTTP (?<m>[A-Z]+) /api/v1/uploads(?:/(?<id>[^\s/?]+))? responded (?<s>\d{3}) in [\d.]+ ms(?: \[Upload-(?:Offset|Length) (?<n>\d+)\])?")]
    private static partial Regex UploadRequestRegex();

    [GeneratedRegex(@"\] Saved .+ as .+ \(\d+ bytes")]
    private static partial Regex SavedRegex();

    [GeneratedRegex(@"\] Upload \S+ not saved:")]
    private static partial Regex NotSavedRegex();
}
