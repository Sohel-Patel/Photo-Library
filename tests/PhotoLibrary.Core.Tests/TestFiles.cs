using System.Buffers.Binary;
using System.Text;

namespace PhotoLibrary.Core.Tests;

/// <summary>
/// Makes tiny test files in code, so the repository needs no real photos.
/// The files have no picture inside, only the parts the tests read (EXIF, movie header).
/// </summary>
internal static class TestFiles
{
    /// <summary>
    /// A tiny JPEG. With <paramref name="dateTaken"/> it has an EXIF "DateTimeOriginal",
    /// for example "2024:07:15 18:30:00". With <paramref name="offset"/> (for example "+05:30")
    /// it also has "OffsetTimeOriginal".
    /// </summary>
    public static byte[] Jpeg(string? dateTaken = null, string? offset = null)
    {
        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]); // start of image

        if (dateTaken is not null)
        {
            var tiff = ExifTiff(dateTaken, offset);
            var exif = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
            var length = (ushort)(exif.Length + 2); // the length counts its own 2 bytes

            jpeg.Write([0xFF, 0xE1]); // APP1 = the EXIF block
            jpeg.Write([(byte)(length >> 8), (byte)length]);
            jpeg.Write(exif);
        }

        jpeg.Write([0xFF, 0xD9]); // end of image
        return jpeg.ToArray();
    }

    /// <summary>A tiny MP4 with only a movie header that says when the video was made.</summary>
    public static byte[] Mp4(DateTime createdUtc)
    {
        // "ftyp" box: says this is an MP4.
        var ftyp = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(ftyp, 20);
        "ftypisom"u8.CopyTo(ftyp.AsSpan(4));
        "isom"u8.CopyTo(ftyp.AsSpan(16));

        // "mvhd" box (version 0): QuickTime stores times as seconds since 1 January 1904, UTC.
        var mvhd = new byte[108];
        BinaryPrimitives.WriteUInt32BigEndian(mvhd, 108);
        "mvhd"u8.CopyTo(mvhd.AsSpan(4));
        var seconds = (uint)(createdUtc - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), seconds);  // created
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), seconds);  // modified
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(20), 1000);     // time scale
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(28), 0x00010000); // play rate 1.0
        BinaryPrimitives.WriteUInt16BigEndian(mvhd.AsSpan(32), 0x0100);   // volume 1.0

        // "moov" box: holds the movie header.
        var moov = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(moov, (uint)(8 + mvhd.Length));
        "moov"u8.CopyTo(moov.AsSpan(4));

        return [.. ftyp, .. moov, .. mvhd];
    }

    /// <summary>Writes the bytes to a new file in the folder and returns its path.</summary>
    public static string Save(TempFolder folder, string name, byte[] bytes)
    {
        Directory.CreateDirectory(folder.Path);
        var path = Path.Combine(folder.Path, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// The EXIF data (TIFF format, little-endian): IFD0 points to the "Exif sub-IFD",
    /// which holds the date fields.
    /// </summary>
    private static byte[] ExifTiff(string dateTaken, string? offset)
    {
        const int ifd0Start = 8;
        const int ifd0Size = 2 + 12 + 4;             // count, 1 entry, next-IFD offset
        const int subIfdStart = ifd0Start + ifd0Size;

        var entries = offset is null ? 1 : 2;
        var subIfdSize = 2 + 12 * entries + 4;
        var dataStart = subIfdStart + subIfdSize;

        var dateBytes = Encoding.ASCII.GetBytes(dateTaken + "\0");
        var offsetBytes = offset is null ? [] : Encoding.ASCII.GetBytes(offset + "\0");

        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream); // BinaryWriter writes little-endian

        // TIFF header: "II" = little-endian, 42, where IFD0 starts.
        w.Write("II"u8);
        w.Write((ushort)42);
        w.Write((uint)ifd0Start);

        // IFD0: one entry, the pointer to the Exif sub-IFD (tag 0x8769).
        w.Write((ushort)1);
        WriteEntry(w, tag: 0x8769, type: 4, count: 1, value: subIfdStart);
        w.Write((uint)0); // no next IFD

        // Exif sub-IFD: DateTimeOriginal (0x9003) and maybe OffsetTimeOriginal (0x9011). Type 2 = text.
        w.Write((ushort)entries);
        WriteEntry(w, tag: 0x9003, type: 2, count: dateBytes.Length, value: dataStart);
        if (offset is not null)
        {
            WriteEntry(w, tag: 0x9011, type: 2, count: offsetBytes.Length, value: dataStart + dateBytes.Length);
        }
        w.Write((uint)0);

        // The text values the entries point to.
        w.Write(dateBytes);
        w.Write(offsetBytes);

        w.Flush();
        return stream.ToArray();
    }

    private static void WriteEntry(BinaryWriter w, ushort tag, ushort type, int count, int value)
    {
        w.Write(tag);
        w.Write(type);
        w.Write((uint)count);
        w.Write((uint)value);
    }
}
