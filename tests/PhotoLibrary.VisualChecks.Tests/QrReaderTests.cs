using ImageMagick;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace PhotoLibrary.VisualChecks.Tests;

public sealed class QrReaderTests
{
    /// <summary>
    /// The codes of invites hold the server's key since task 5.4e. One look at such a picture missed about one code in five, and check 4.6 failed
    /// on a page that was right.
    /// </summary>
    [Fact]
    public void BigCodes_AsThePageShowsThem_AreAllRead_AndNeverWrong()
    {
        var random = new Random(54);
        for (var i = 0; i < 40; i++)
        {
            var link = $"http://127.0.0.1:5999/invite#v=1&id={new Guid(Bytes(random, 16))}&code={Convert.ToHexString(Bytes(random, 11))}"
                + $"&name=Family%20PC&also=https%3A%2F%2Fk-{Convert.ToHexString(Bytes(random, 26))}.photolibrary.invalid%3A50123";

            Assert.Equal(link, QrReader.Decode(Picture(link, 318)));
        }
    }

    [Fact]
    public void PictureWithoutACode_IsNotRead()
    {
        using var empty = new MagickImage(MagickColors.White, 200, 200);
        Assert.Null(QrReader.Decode(empty.ToByteArray(MagickFormat.Png)));
    }

    private static byte[] Bytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }

    private static byte[] Picture(string text, uint size)
    {
        var hints = new QrCodeEncodingOptions { ErrorCorrection = ErrorCorrectionLevel.M, Margin = 4 };
        BitMatrix code = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0, hints.Hints);
        var gray = new byte[code.Width * code.Height];
        for (var i = 0; i < gray.Length; i++)
        {
            gray[i] = code[i % code.Width, i / code.Width] ? (byte)0 : (byte)255;
        }

        using var image = new MagickImage(gray, new PixelReadSettings((uint)code.Width, (uint)code.Height, StorageType.Char, "R")) { FilterType = FilterType.Point };
        image.Resize(size, size); // the page draws the squares 4 or 5 pixels wide
        return image.ToByteArray(MagickFormat.Png);
    }
}
