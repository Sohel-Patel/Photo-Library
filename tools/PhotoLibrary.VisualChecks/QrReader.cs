using ImageMagick;
using ZXing;
using ZXing.Common;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Reads a QR code from a picture (a screenshot), the way a phone's scanner would. Used to prove what the page really shows.
/// A phone sees the code many times, from many distances. This reader (ZXing) finds about one in five of the big codes (since task 5.4e they hold the
/// server's key) not at all at one size, also when the picture is perfect, so it looks at the same picture at several sizes, straight and a little turned. The error correction
/// inside a QR code means that it is read right or not at all, so more tries never make a wrong code pass.
/// </summary>
public static class QrReader
{
    private static readonly int[] SizesInPercent = [100, 150, 200, 300, 125, 250, 75, 110, 175];
    private static readonly int[] Turns = [0, 4, -7, 12];

    /// <summary>The text of the QR code in the picture, or null when none can be read.</summary>
    public static string? Decode(byte[] pictureBytes)
    {
        foreach (var (turn, size) in Turns.SelectMany(turn => SizesInPercent.Select(size => (turn, size))))
        {
            using var image = new MagickImage(pictureBytes);
            if (size != 100)
            {
                image.FilterType = FilterType.Triangle;
                image.Resize(new Percentage(size));
            }

            if (turn != 0)
            {
                image.BackgroundColor = MagickColors.White;
                image.Rotate(turn);
                image.ResetPage();
            }

            if (DecodeOnce(image) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    private static string? DecodeOnce(MagickImage image)
    {
        image.ColorAlpha(MagickColors.White); // a screenshot may have a see-through channel: the pixel order must be plain RGB
        var pixels = image.GetPixelsUnsafe().ToByteArray(PixelMapping.RGB)!;
        var source = new RGBLuminanceSource(pixels, (int)image.Width, (int)image.Height, RGBLuminanceSource.BitmapFormat.RGB24);
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true } };
        return reader.Decode(source)?.Text;
    }
}
