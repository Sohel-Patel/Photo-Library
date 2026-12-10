using QRCoder;

namespace PhotoLibrary.Web.Pairing;

/// <summary>
/// Draws a QR code from text, in the browser. The result is a <c>data:image/png</c> link for an <c>&lt;img&gt;</c>,
/// so no HTML from anywhere is put into the page.
/// </summary>
internal static class QrImage
{
    /// <summary>Pixels of one square of the code. The page scales the picture with CSS.</summary>
    private const int PixelsPerModule = 8;

    /// <summary>The picture of <paramref name="text"/> as a data link. Error correction M: easy to scan from a screen.</summary>
    public static string ToDataUri(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(PixelsPerModule);
        return "data:image/png;base64," + Convert.ToBase64String(png);
    }
}
