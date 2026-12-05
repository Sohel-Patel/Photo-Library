using ImageMagick;

namespace PhotoLibrary.Core.Tests;

/// <summary>
/// Makes real pictures in code for the thumbnail tests, so the repository needs no photo files.
/// (<see cref="TestFiles"/> makes files with no picture inside; these here can really be shown.)
/// </summary>
internal static class TestImages
{
    /// <summary>
    /// A JPEG that is red on the left half and blue on the right half, so a test can see which way
    /// it was turned. <paramref name="orientation"/> is saved as the EXIF rotation tag, like a phone does.
    /// </summary>
    public static byte[] Jpeg(int width, int height, Orientation orientation = Orientation.TopLeft)
    {
        using var image = new MagickImage(MagickColors.Blue, (uint)width, (uint)height);
        using var redHalf = new MagickImage(MagickColors.Red, (uint)width / 2, (uint)height);
        image.Composite(redHalf, 0, 0, CompositeOperator.Over);

        // The rotation must be both in an EXIF block and on the image, or the JPEG writer leaves it out.
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)orientation);
        image.SetProfile(exif);
        image.Orientation = orientation;

        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>
    /// A HEIF photo (the file type behind .heic). The image library cannot WRITE real HEIC (that needs
    /// an HEVC encoder), so we write AVIF, which uses the same HEIF file structure, and set the
    /// file's "brand" to "mif1" (plain HEIF). Our type detector then sees image/heif.
    /// </summary>
    public static byte[] Heif(int width, int height)
    {
        using var image = new MagickImage(MagickColors.Green, (uint)width, (uint)height);
        var bytes = image.ToByteArray(MagickFormat.Avif);

        // Bytes 4-7 are "ftyp", bytes 8-11 are the brand ("avif").
        "mif1"u8.CopyTo(bytes.AsSpan(8));
        return bytes;
    }

    /// <summary>
    /// A very big grey JPEG (for example 16384 x 12288 = 200 MP) that is still small on disk
    /// (about 800 KB) and fast to make. The image library would need about 600 MB of memory to make
    /// it, so we write the JPEG bytes ourselves.
    /// </summary>
    /// <remarks>
    /// How: a JPEG stores the picture in 8 x 8 blocks. A block that is all one grey needs only two
    /// codes: "no change in brightness" and "end of block". We give each code the 1-bit value 0, so every
    /// block is two 0 bits, and the picture data is just zero bytes.
    /// </remarks>
    public static byte[] HugeGreyJpeg(int width, int height)
    {
        using var jpeg = new MemoryStream();

        void Segment(byte marker, byte[] data)
        {
            var length = data.Length + 2; // the length counts its own 2 bytes
            jpeg.Write([0xFF, marker, (byte)(length >> 8), (byte)length]);
            jpeg.Write(data);
        }

        jpeg.Write([0xFF, 0xD8]); // start of image

        // Quantization table 0: all 1s (it does not matter, every value is 0 anyway).
        var quantization = new byte[65];
        Array.Fill(quantization, (byte)1);
        quantization[0] = 0x00;
        Segment(0xDB, quantization);

        // Frame: 8 bits, height, width, 1 component (grey), no subsampling, quantization table 0.
        Segment(0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0]);

        // Two Huffman tables with one code each: the 1-bit code "0" means symbol 0.
        // DC table: symbol 0 = "brightness did not change". AC table: symbol 0 = "end of block".
        var huffman = new byte[18];
        huffman[1] = 1; // one code of length 1; huffman[17] = the symbol 0
        huffman[0] = 0x00; // DC table 0
        Segment(0xC4, huffman);
        var acHuffman = (byte[])huffman.Clone();
        acHuffman[0] = 0x10; // AC table 0
        Segment(0xC4, acHuffman);

        // Start of scan: component 1 uses tables 0 and 0.
        Segment(0xDA, [1, 1, 0x00, 0, 63, 0]);

        // The picture: 2 bits (both 0) per 8 x 8 block. Unused bits in the last byte must be 1s.
        var blocks = (long)((width + 7) / 8) * ((height + 7) / 8);
        var bits = blocks * 2;
        var data = new byte[(bits + 7) / 8];
        var usedBitsInLastByte = (int)(bits % 8);
        if (usedBitsInLastByte != 0)
        {
            data[^1] = (byte)(0xFF >> usedBitsInLastByte);
        }

        jpeg.Write(data);
        jpeg.Write([0xFF, 0xD9]); // end of image
        return jpeg.ToArray();
    }
}
