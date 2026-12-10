using ImageMagick;
using ZXing;
using ZXing.Common;

namespace PhotoLibrary.VisualChecks;

/// <summary>Reads a QR code from a picture (a screenshot), the way a phone's scanner would. Used to prove what the page really shows.</summary>
public static class QrReader
{
    /// <summary>The text of the QR code in the picture, or null when none can be read.</summary>
    public static string? Decode(byte[] pictureBytes)
    {
        using var image = new MagickImage(pictureBytes);
        image.ColorAlpha(MagickColors.White); // a screenshot may have a see-through channel: the pixel order must be plain RGB
        var pixels = image.GetPixelsUnsafe().ToByteArray(PixelMapping.RGB)!;
        var source = new RGBLuminanceSource(pixels, (int)image.Width, (int)image.Height, RGBLuminanceSource.BitmapFormat.RGB24);
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true } };
        return reader.Decode(source)?.Text;
    }
}
