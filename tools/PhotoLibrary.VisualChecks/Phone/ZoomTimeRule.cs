using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// One zoom of check 3.3 step A6l, split by the page's own clock: from the finger lifting (the double tap) to the sharp original on the
/// picture.
/// </summary>
/// <param name="Photo">Which photo (its file name), for the printout.</param>
/// <param name="WaitMs">Finger lifted -> the page asks for the original (double-tap detection and the zoom itself).</param>
/// <param name="DownloadMs">The original asked -> its last byte arrived (Wi-Fi, server and the app's file proxy). NaN when the browser has no
/// timing entry for the request: then <see cref="DecodeMs"/> is NaN too and only <see cref="TotalMs"/> is known.</param>
/// <param name="DecodeMs">Last byte -> decoded and on the picture (<c>img.decode()</c>).</param>
/// <param name="TotalMs">Finger lifted -> on the picture: what the person waits for. The rule judges this.</param>
/// <param name="Bytes">Size of the original as it came over the network (0 when not known).</param>
public sealed record ZoomSample(string Photo, double WaitMs, double DownloadMs, double DecodeMs, double TotalMs, double Bytes)
{
    /// <summary>
    /// Builds a sample from the page's marks (all in <c>performance.now()</c> milliseconds of the page).
    /// <paramref name="responseEnd"/> is null when the browser has no timing entry for the request.
    /// </summary>
    public static ZoomSample FromMarks(string photo, double fingerUp, double asked, double? responseEnd, double loaded, double bytes = 0) =>
        responseEnd is { } end
            ? new ZoomSample(photo, asked - fingerUp, end - asked, loaded - end, loaded - fingerUp, bytes)
            : new ZoomSample(photo, asked - fingerUp, double.NaN, double.NaN, loaded - fingerUp, bytes);

    /// <summary>"IMG_1.jpg: 1090 ms = wait 11 + download 876 (3.8 MB) + decode 202".</summary>
    public string Describe()
    {
        var size = Bytes > 0 ? string.Format(CultureInfo.InvariantCulture, " ({0:0.0} MB)", Bytes / 1048576.0) : "";
        return double.IsNaN(DownloadMs)
            ? string.Format(CultureInfo.InvariantCulture, "{0}: {1:0} ms = wait {2:0} + download and decode {3:0} (not split: no request timing)", Photo, TotalMs, WaitMs, TotalMs - WaitMs)
            : string.Format(CultureInfo.InvariantCulture, "{0}: {1:0} ms = wait {2:0} + download {3:0}{4} + decode {5:0}", Photo, TotalMs, WaitMs, DownloadMs, size, DecodeMs);
    }
}

/// <summary>
/// The time rule of check 3.3 step A6l (owner's decision after gate 3.9c, 2026-12-15): the sharp original must be on the picture in under
/// 1 second after a double tap, judged by the MEDIAN of 3 zooms on 3 different photos (one slow Wi-Fi moment does not decide), and any
/// single zoom over 2 seconds still fails. Only judged on a real phone (an emulator's time is printed).
/// </summary>
public static class ZoomTimeRule
{
    public const int Samples = 3;
    public const double MedianLimitMs = 1000;
    public const double SingleLimitMs = 2000;

    /// <summary>The middle value (for an even count, the mean of the two middle values).</summary>
    public static double Median(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            throw new ArgumentException("No values.", nameof(values));
        }

        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The verdict and one sentence with every number. Fewer than <see cref="Samples"/> zooms (or the same photo twice) fail.</summary>
    public static (bool Passed, string Text) Judge(IReadOnlyList<ZoomSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var photos = samples.Select(s => s.Photo).Distinct(StringComparer.Ordinal).Count();
        if (samples.Count < Samples || photos < Samples)
        {
            return (false, string.Create(CultureInfo.InvariantCulture,
                $"A6l. The sharp original needs {Samples} zooms on {Samples} different photos to be judged; only {samples.Count} zoom(s) on {photos} photo(s) were measured"));
        }

        var median = Median(samples.Select(s => s.TotalMs).ToList());
        var slowest = samples.Max(s => s.TotalMs);
        var passed = median <= MedianLimitMs && slowest <= SingleLimitMs;
        var text = string.Create(CultureInfo.InvariantCulture,
            $"A6l. ...and the sharp original is on the picture in at most 1 second (median of {samples.Count} zooms on {photos} photos: {median:0} ms, limit {MedianLimitMs:0}; slowest {slowest:0} ms, limit {SingleLimitMs:0})");
        return (passed, text);
    }
}
