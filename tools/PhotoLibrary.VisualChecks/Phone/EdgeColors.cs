using System.Globalization;
using ImageMagick;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>A picture as plain red / green / blue bytes (3 per pixel), so the pixel rules can be tested without a phone.</summary>
public sealed class PixelGrid(int width, int height, byte[] rgb)
{
    public int Width => width;

    public int Height => height;

    public (byte R, byte G, byte B) At(int x, int y)
    {
        var index = ((y * width) + x) * 3;
        return (rgb[index], rgb[index + 1], rgb[index + 2]);
    }

    /// <summary>Reads a PNG (a screenshot).</summary>
    public static PixelGrid FromPng(byte[] png)
    {
        using var image = new MagickImage(png);
        using var pixels = image.GetPixelsUnsafe();
        var bytes = pixels.ToByteArray(PixelMapping.RGB) ?? throw new VisualCheckException("The screenshot has no pixels.");
        return new PixelGrid((int)image.Width, (int)image.Height, bytes);
    }

    /// <summary>A grid of one colour (for tests).</summary>
    public static PixelGrid Filled(int width, int height, byte r, byte g, byte b)
    {
        var bytes = new byte[width * height * 3];
        for (var i = 0; i < bytes.Length; i += 3)
        {
            (bytes[i], bytes[i + 1], bytes[i + 2]) = (r, g, b);
        }

        return new PixelGrid(width, height, bytes);
    }

    /// <summary>Paints a rectangle (for tests).</summary>
    public void Paint(int left, int top, int right, int bottom, byte r, byte g, byte b)
    {
        for (var y = Math.Max(0, top); y < Math.Min(height, bottom); y++)
        {
            for (var x = Math.Max(0, left); x < Math.Min(width, right); x++)
            {
                var index = ((y * width) + x) * 3;
                (rgb[index], rgb[index + 1], rgb[index + 2]) = (r, g, b);
            }
        }
    }
}

/// <summary>
/// Check 3.R, rule R5: the strip behind the status bar (and the navigation bar) has the page's colour, is not purple, and the icons on it
/// can be seen. Android draws the clock and the battery in dark or light; on a strip of the wrong colour they vanish (white on white).
/// </summary>
public static class EdgeColors
{
    /// <summary>The most common colour in the rectangle and how many pixels differ clearly from it (the icons, the clock).</summary>
    public sealed record StripReading(byte R, byte G, byte B, int Pixels, int IconPixels, int FaintIconPixels = 0)
    {
        public string Rgb => string.Create(CultureInfo.InvariantCulture, $"rgb({R}, {G}, {B})");
    }

    public static StripReading Read(PixelGrid grid, ScreenRect strip)
    {
        var left = Math.Clamp(strip.Left, 0, grid.Width);
        var right = Math.Clamp(strip.Right, 0, grid.Width);
        var top = Math.Clamp(strip.Top, 0, grid.Height);
        var bottom = Math.Clamp(strip.Bottom, 0, grid.Height);

        // The most common colour (each channel rounded to 4 levels of 8 so that a small noise does not split it).
        var counts = new Dictionary<int, int>();
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var (r, g, b) = grid.At(x, y);
                var key = ((r >> 3) << 16) | ((g >> 3) << 8) | (b >> 3);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        var pixels = counts.Values.Sum();
        if (pixels == 0)
        {
            return new StripReading(0, 0, 0, 0, 0);
        }

        var winner = counts.MaxBy(pair => pair.Value).Key;
        var (dominantR, dominantG, dominantB) = ((byte)(((winner >> 16) & 31) << 3 | 4), (byte)(((winner >> 8) & 31) << 3 | 4), (byte)((winner & 31) << 3 | 4));

        var icons = 0;
        var faint = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var (r, g, b) = grid.At(x, y);
                var difference = Math.Abs(Luma(r, g, b) - Luma(dominantR, dominantG, dominantB));
                if (difference >= FaintLimit)
                {
                    faint++;
                }

                if (difference >= 0.35)
                {
                    icons++;
                }
            }
        }

        return new StripReading(dominantR, dominantG, dominantB, pixels, icons, faint);
    }

    /// <summary>A pixel this different from the strip is a faint icon: drawn, but with less contrast than the 0.35 the app demands of its own icons.</summary>
    private const double FaintLimit = 0.15;

    private static double Luma(byte r, byte g, byte b) => ((0.2126 * r) + (0.7152 * g) + (0.0722 * b)) / 255.0;


    /// <summary>
    /// The navigation bar's icons are drawn by the PHONE, not the app: the app only asks for light or dark icons, and a phone may ignore
    /// that (ColorOS draws its three buttons in a fixed mid-grey). The 0.35 limit stays for everything the app controls (the status bar,
    /// the colours). Here, "the icons cannot be seen" is only a WARNING when the strip has the right colour and the icons are drawn
    /// with a faint contrast (<paramref name="faintIconPixels"/> of them, at least <paramref name="minIconPixels"/>): the phone chose
    /// them. Icons that are not drawn at all, or a strip of the wrong colour, stay failures.
    /// </summary>
    public static (IReadOnlyList<LayoutProblem> Failures, IReadOnlyList<LayoutProblem> Warnings) SplitPhoneControlled(
        IReadOnlyList<LayoutProblem> problems, StripReading reading, int minIconPixels)
    {
        var colourIsRight = !problems.Any(p => p.Title.Contains("is not", StringComparison.Ordinal) || p.Title.Contains("purple", StringComparison.Ordinal));
        var phoneDrewFaintIcons = colourIsRight && reading.FaintIconPixels >= minIconPixels;
        var failures = new List<LayoutProblem>();
        var warnings = new List<LayoutProblem>();
        foreach (var problem in problems)
        {
            if (phoneDrewFaintIcons && problem.Title.StartsWith("The icons on", StringComparison.Ordinal))
            {
                warnings.Add(problem with
                {
                    Title = problem.Title + " well (phone-controlled)",
                    Detail = $"{reading.FaintIconPixels} pixels are drawn with a faint contrast, under the 0.35 the app demands of its own icons; the phone draws these icons itself and ignored the app's light / dark request",
                });
            }
            else
            {
                failures.Add(problem);
            }
        }

        return (failures, warnings);
    }
    /// <summary>The colour the strip should have (<paramref name="expectedColour"/>, called <paramref name="expected"/> in the report: the page colour, or black in the viewer) against what it is. Returns the problems, empty when it is fine.</summary>
    public static IReadOnlyList<LayoutProblem> Judge(StripReading reading, (byte R, byte G, byte B) expectedColour, string expected, string stripName, int minIconPixels)
    {
        var problems = new List<LayoutProblem>();
        if (reading.Pixels == 0)
        {
            return problems;
        }

        var (er, eg, eb) = expectedColour;
        var near = Math.Abs(reading.R - er) <= 24 && Math.Abs(reading.G - eg) <= 24 && Math.Abs(reading.B - eb) <= 24;
        if (IsPurple(reading))
        {
            problems.Add(new LayoutProblem("R5", $"The strip behind {stripName} is purple", $"its colour is {reading.Rgb}, it should be {expected}"));
        }
        else if (!near)
        {
            problems.Add(new LayoutProblem("R5", $"The strip behind {stripName} is not {expected}", $"its colour is {reading.Rgb}"));
        }

        if (reading.IconPixels < minIconPixels)
        {
            problems.Add(new LayoutProblem("R5", $"The icons on {stripName} cannot be seen",
                $"only {reading.IconPixels} pixels of the strip differ clearly from its colour {reading.Rgb} (the clock and the battery are missing or the same colour as the strip)"));
        }

        return problems;
    }

    /// <summary>
    /// The bands BESIDE the page (task 3.Rc-1): on its side, Android's frame keeps room for the camera (and a 3-button bar) on the left or
    /// the right, and that band shows whatever is behind the app. It must have the page colour (black in the viewer), like the strips behind
    /// the bars. Only from the top to the bottom of the page; a side where the navigation bar stands is left out (it is judged as the
    /// navigation bar, with its icons). Bands narrower than 4 px are not judged.
    /// </summary>
    public static IReadOnlyList<(string Name, ScreenRect Band)> SideBands(ScreenRect webView, int screenWidth, ScreenRect? navigationBar)
    {
        var bands = new List<(string, ScreenRect)>();
        bool NavigationOn(int left, int right) =>
            navigationBar is { } bar && bar.Bottom - bar.Top > bar.Right - bar.Left && bar.Left < right && bar.Right > left;

        if (webView.Left >= 4 && !NavigationOn(0, webView.Left))
        {
            bands.Add(("the band on the left of the page", new ScreenRect(0, webView.Top, webView.Left, webView.Bottom)));
        }

        if (screenWidth - webView.Right >= 4 && !NavigationOn(webView.Right, screenWidth))
        {
            bands.Add(("the band on the right of the page", new ScreenRect(webView.Right, webView.Top, screenWidth, webView.Bottom)));
        }

        return bands;
    }

    /// <summary>Blue-violet like #2b0b98 (the colour the app once used for the safe-area band).</summary>
    public static bool IsPurple(StripReading reading) => reading.B > reading.R + 50 && reading.B > reading.G + 50;
}

/// <summary>Reads the colour text a page gives ("rgb(244, 245, 247)" or "rgba(...)").</summary>
public static class CssColor
{
    public static (byte R, byte G, byte B)? Parse(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"rgba?\(\s*(\d+)[ ,]+(\d+)[ ,]+(\d+)");
        return match.Success
            ? (byte.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), byte.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), byte.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture))
            : null;
    }
}
