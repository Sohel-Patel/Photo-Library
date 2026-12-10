using ImageMagick;
using PhotoLibrary.Web.Pairing;
using ZXing;
using ZXing.Common;

namespace PhotoLibrary.UI.Tests.Pairing;

/// <summary>The QR picture of the web page is drawn with QRCoder here and read back with ZXing, like a phone would read it.</summary>
public sealed class QrImageTests
{
    private const string Link =
        "http://192.168.1.20:5080/pair#v=1&id=0123456789abcdef0123456789abcdef&code=AbCdEfGhIjKlMnOpQrStUv"
        + "&also=http%3A%2F%2F192.168.56.1%3A5080&also=https%3A%2F%2Fphotos.example.org";

    private static string? Read(string dataUri)
    {
        const string prefix = "data:image/png;base64,";
        Assert.StartsWith(prefix, dataUri, StringComparison.Ordinal);
        using var image = new MagickImage(Convert.FromBase64String(dataUri[prefix.Length..]));
        var pixels = image.GetPixelsUnsafe().ToByteArray(PixelMapping.RGB)!;
        var source = new RGBLuminanceSource(pixels, (int)image.Width, (int)image.Height, RGBLuminanceSource.BitmapFormat.RGB24);
        return new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true } }
            .Decode(source)?.Text;
    }

    [Fact]
    public void TheQrCode_ReadsBackAsTheSameText()
    {
        Assert.Equal(Link, Read(QrImage.ToDataUri(Link)));
    }

    [Fact]
    public void ADifferentText_GivesADifferentPicture()
    {
        Assert.NotEqual(QrImage.ToDataUri(Link), QrImage.ToDataUri(Link + "x"));
    }

    [Fact]
    public void TheQrCode_IsAPngPictureOnly_NoHtml()
    {
        var uri = QrImage.ToDataUri("<script>alert(1)</script>");

        Assert.StartsWith("data:image/png;base64,", uri, StringComparison.Ordinal);
        Assert.DoesNotContain('<', uri);
        Assert.Equal("<script>alert(1)</script>", Read(uri));
    }
}
