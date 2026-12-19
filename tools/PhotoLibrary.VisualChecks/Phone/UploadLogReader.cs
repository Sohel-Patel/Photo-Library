using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What the server's log says about the uploads of ONE file (found by its length): how often it was started, where it was taken up again, and whether any piece came twice.</summary>
/// <param name="Starts">How many times an upload of that length was started (POST). One means it was never started over.</param>
/// <param name="ResumeOffsets">The offsets the server named in its HEAD answers after the first piece (where the app was told to go on).</param>
/// <param name="RepeatedPieces">PATCH calls that began at an offset that was already sent, or somewhere else than the server's last HEAD said.</param>
/// <param name="LastOffset">The highest offset a PATCH began at.</param>
public sealed record FileUploadLogSummary(int Starts, IReadOnlyList<long> ResumeOffsets, int RepeatedPieces, long LastOffset)
{
    /// <summary>Started once, taken up again at least once from a saved place above 0, and no piece sent twice.</summary>
    public bool WentOnFromItsSavedPlace => Starts == 1 && ResumeOffsets.Count > 0 && RepeatedPieces == 0;
}

/// <summary>
/// Reads the server's request log (lines like <c>HTTP PATCH /api/v1/uploads/&lt;id&gt; responded 204 in 3 ms [Upload-Offset 8388608]</c>) for the upload of
/// one file. This counts only that file: other uploads (and other traffic on the same link) are not in it. Gate 3.9c, attempt 7: Part D added up
/// every byte of the port, and the leftovers of other steps made it fail.
/// </summary>
public static class UploadLogReader
{
    private static readonly Regex Request = new(
        @"HTTP (?<method>POST|HEAD|PATCH) /api/v1/uploads(?:/(?<id>[0-9a-f]+-[0-9a-f]+))? responded (?<status>\d+) .*?\[(?:Upload-Length (?<length>\d+)|Upload-Offset (?<offset>\d+))\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Like Request, but the bracket at the end is optional: a failed answer (404, 409 ...) has none, and a diagnosis needs it too.
    private static readonly Regex AnyUploadRequest = new(
        @"HTTP (?<method>POST|HEAD|PATCH|DELETE) /api/v1/uploads(?:/(?<id>[0-9a-f]+-[0-9a-f]+))? responded (?<status>\d+)(?: .*?\[(?:Upload-Length (?<length>\d+)|Upload-Offset (?<offset>\d+))\])?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// For a failure message: the server-log lines of the uploads of ONE file (found by its length), each with a plain label: a new upload was
    /// created (POST), the offset the server answered (HEAD), a piece the app sent starting at an offset (PATCH, with the status the server answered).
    /// Other files' lines are left out.
    /// </summary>
    public static List<string> ExplainFile(IEnumerable<string> logLines, long uploadLength)
    {
        ArgumentNullException.ThrowIfNull(logLines);
        var result = new List<string>();
        var ours = new HashSet<string>();
        var inOurs = false;
        var starts = 0;
        foreach (var line in logLines)
        {
            var m = AnyUploadRequest.Match(line);
            if (!m.Success)
            {
                continue;
            }

            var time = line.Length >= 10 && line[0] == '[' ? line[1..9] : "?";
            var method = m.Groups["method"].Value;
            var status = m.Groups["status"].Value;
            if (method == "POST")
            {
                inOurs = m.Groups["length"].Success && long.Parse(m.Groups["length"].Value) == uploadLength && status == "201";
                if (inOurs)
                {
                    starts++;
                    result.Add($"{time}  NEW UPLOAD CREATED (POST, answer {status}, start number {starts}, length {uploadLength:N0})");
                }

                continue;
            }

            if (!m.Groups["id"].Success)
            {
                continue;
            }

            var id = m.Groups["id"].Value;
            if (inOurs && ours.Count == starts - 1)
            {
                ours.Add(id);
            }

            if (!ours.Contains(id))
            {
                continue;
            }

            var offset = m.Groups["offset"].Success ? long.Parse(m.Groups["offset"].Value) : -1;
            var shortId = id[^6..];
            result.Add(method == "DELETE" ? $"{time}  app DELETED the upload (answer {status}, upload ...{shortId})" : method == "HEAD"
                ? $"{time}  server answered HEAD: it has {offset:N0} bytes (answer {status}, upload ...{shortId})"
                : $"{time}  app sent a piece (PATCH) starting at {offset:N0}, server answered {status} (upload ...{shortId})");
        }

        return result;
    }

    public static FileUploadLogSummary ForFile(IEnumerable<string> logLines, long uploadLength)
    {
        ArgumentNullException.ThrowIfNull(logLines);
        var starts = 0;
        string? id = null;
        var resumes = new List<long>();
        var sentFrom = new HashSet<long>();
        var repeated = 0;
        long last = 0;
        long? headOffset = null;
        var seenPatch = false;
        var inOurs = false;

        foreach (var line in logLines)
        {
            var m = Request.Match(line);
            if (!m.Success)
            {
                continue;
            }

            var method = m.Groups["method"].Value;
            if (method == "POST")
            {
                // A new upload begins: ours when it has our length; the one before it ends.
                inOurs = m.Groups["length"].Success && long.Parse(m.Groups["length"].Value) == uploadLength && m.Groups["status"].Value == "201";
                if (inOurs)
                {
                    starts++;
                    id = null;
                    seenPatch = false;
                    headOffset = null;
                }

                continue;
            }

            if (!inOurs || !m.Groups["id"].Success || !m.Groups["offset"].Success)
            {
                continue;
            }

            id ??= m.Groups["id"].Value;
            if (id != m.Groups["id"].Value)
            {
                continue;
            }

            var offset = long.Parse(m.Groups["offset"].Value);
            if (method == "HEAD")
            {
                headOffset = offset;
                if (seenPatch && offset > 0)
                {
                    resumes.Add(offset);
                }

                continue;
            }

            // PATCH: it must begin where the last HEAD said, and never at an offset that was already sent.
            if (!sentFrom.Add(offset) || (headOffset is { } expected && expected != offset))
            {
                repeated++;
            }

            seenPatch = true;
            headOffset = null;
            last = Math.Max(last, offset);
        }

        return new FileUploadLogSummary(starts, resumes, repeated, last);
    }
}
