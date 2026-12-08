using ImageMagick;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// How sharp a picture is, as one number (task 3.3f-2): the check takes a REAL screenshot of the phone while a photo is zoomed, before and
/// after the original has loaded on top of the preview, and the second one must score clearly higher. A blurred (stretched) picture has
/// small steps from one pixel to the next; a sharp one has big steps where there are edges. So the score is the average squared step
/// between neighbouring pixels of the grey picture.
/// </summary>
public static class ImageSharpness
{
    /// <summary>The average squared difference between each pixel and the one to its right and the one below it. 0 for a flat picture.</summary>
    public static double Score(byte[] grey, int width, int height)
    {
        if (width < 2 || height < 2 || grey.Length < width * height)
        {
            throw new ArgumentException("The picture must be at least 2 x 2 pixels and have one byte per pixel.", nameof(grey));
        }

        double sum = 0;
        long count = 0;
        for (var y = 0; y < height - 1; y++)
        {
            for (var x = 0; x < width - 1; x++)
            {
                double here = grey[(y * width) + x];
                double right = grey[(y * width) + x + 1] - here;
                double below = grey[((y + 1) * width) + x] - here;
                sum += (right * right) + (below * below);
                count += 2;
            }
        }

        return sum / count;
    }

    /// <summary>The score of a rectangle of a PNG (a phone screenshot). The rectangle is cut to the picture's size when it reaches past it.</summary>
    public static double ScoreOfCrop(byte[] png, int left, int top, int width, int height)
    {
        using var image = new MagickImage(png);
        var cropWidth = (uint)Math.Min(width, (int)image.Width - left);
        var cropHeight = (uint)Math.Min(height, (int)image.Height - top);
        image.Crop(new MagickGeometry(left, top, cropWidth, cropHeight));
        image.ResetPage();
        image.ColorSpace = ColorSpace.Gray;
        using var pixels = image.GetPixels();
        var bytes = pixels.ToByteArray("R") ?? throw new InvalidOperationException("The screenshot has no pixels.");
        return Score(bytes, (int)image.Width, (int)image.Height);
    }
}
